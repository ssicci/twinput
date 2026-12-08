// USB serial link: parses Twinput protocol lines and feeds an ordered report queue to BLE.
// Protocol: docs/dongle.md

#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "driver/usb_serial_jtag.h"
#include "esp_log.h"
#include "esp_system.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/semphr.h"
#include "freertos/task.h"

#include "twinput.h"

static const char *TAG = "link";

#define TW_LINE_MAX 128
#define QUEUE_LEN 64

typedef enum { ITEM_KEYBOARD, ITEM_MOUSE, ITEM_CONSUMER } item_type_t;

typedef struct {
    item_type_t type;
    union {
        uint8_t kb[TW_KB_REPORT_LEN];
        uint16_t consumer;  // media key usage, 0 = released
        struct {
            int32_t dx, dy, wheel;
            uint8_t buttons;
        } m;
    };
} item_t;

static item_t s_queue[QUEUE_LEN];
static int s_head, s_count;
static SemaphoreHandle_t s_queue_lock;
static SemaphoreHandle_t s_queue_ready;  // counts nothing; just wakes the sender
static SemaphoreHandle_t s_tx_lock;
static volatile uint32_t s_sent;  // reports handed to BLE since boot
static volatile uint16_t s_consumer_held;  // media key usage last sent as pressed, 0 = none

// ---- output ----

static void out_line(const char *fmt, ...)
{
    char buf[384];  // STATUS is about 230 characters with a 20-character name
    va_list ap;
    va_start(ap, fmt);
    int n = vsnprintf(buf, sizeof(buf) - 1, fmt, ap);
    va_end(ap);
    if (n < 0) {
        return;
    }
    if (n > (int)sizeof(buf) - 2) {
        n = sizeof(buf) - 2;
    }
    buf[n++] = '\n';
    xSemaphoreTake(s_tx_lock, portMAX_DELAY);
    // Short timeout: when no host has the port open, output is dropped instead of blocking.
    usb_serial_jtag_write_bytes(buf, n, pdMS_TO_TICKS(20));
    xSemaphoreGive(s_tx_lock);
}

// ---- queue ----

static int queue_count(void)
{
    xSemaphoreTake(s_queue_lock, portMAX_DELAY);
    int n = s_count;
    xSemaphoreGive(s_queue_lock);
    return n;
}

static void queue_clear(void)
{
    xSemaphoreTake(s_queue_lock, portMAX_DELAY);
    s_head = 0;
    s_count = 0;
    xSemaphoreGive(s_queue_lock);
}

// Appends an item; waits briefly for room when full. Returns false if it had to be dropped.
static bool queue_push(const item_t *it)
{
    for (int tries = 0; tries < 50; tries++) {
        xSemaphoreTake(s_queue_lock, portMAX_DELAY);
        if (s_count < QUEUE_LEN) {
            s_queue[(s_head + s_count) % QUEUE_LEN] = *it;
            s_count++;
            xSemaphoreGive(s_queue_lock);
            xSemaphoreGive(s_queue_ready);
            return true;
        }
        xSemaphoreGive(s_queue_lock);
        vTaskDelay(pdMS_TO_TICKS(2));
    }
    return false;
}

static bool fits(int32_t v, int32_t lo, int32_t hi)
{
    return v >= lo && v <= hi;
}

// Merges a mouse input into the last queued mouse report when the buttons are unchanged.
static bool queue_push_mouse(int32_t dx, int32_t dy, uint8_t buttons, int32_t wheel)
{
    xSemaphoreTake(s_queue_lock, portMAX_DELAY);
    if (s_count > 0) {
        item_t *tail = &s_queue[(s_head + s_count - 1) % QUEUE_LEN];
        if (tail->type == ITEM_MOUSE && tail->m.buttons == buttons) {
            int32_t nx = tail->m.dx + dx, ny = tail->m.dy + dy, nw = tail->m.wheel + wheel;
            if (fits(nx, -32767, 32767) && fits(ny, -32767, 32767) && fits(nw, -127, 127)) {
                tail->m.dx = nx;
                tail->m.dy = ny;
                tail->m.wheel = nw;
                xSemaphoreGive(s_queue_lock);
                xSemaphoreGive(s_queue_ready);
                return true;
            }
        }
    }
    xSemaphoreGive(s_queue_lock);
    item_t it = {.type = ITEM_MOUSE};
    it.m.dx = dx;
    it.m.dy = dy;
    it.m.wheel = wheel;
    it.m.buttons = buttons;
    return queue_push(&it);
}

static bool queue_pop(item_t *out)
{
    xSemaphoreTake(s_queue_lock, portMAX_DELAY);
    bool ok = s_count > 0;
    if (ok) {
        *out = s_queue[s_head];
        s_head = (s_head + 1) % QUEUE_LEN;
        s_count--;
    }
    xSemaphoreGive(s_queue_lock);
    return ok;
}

static void sender_task(void *arg)
{
    item_t it;
    for (;;) {
        xSemaphoreTake(s_queue_ready, pdMS_TO_TICKS(100));
        while (queue_pop(&it)) {
            if (ble_state() != TW_BLE_CONNECTED) {
                continue;  // dropped: nothing is replayed after a reconnect
            }
            if (it.type == ITEM_KEYBOARD) {
                if (ble_send_keyboard(it.kb)) s_sent++;
            } else if (it.type == ITEM_CONSUMER) {
                if (ble_send_consumer(it.consumer)) s_sent++;
            } else {
                uint8_t r[TW_MOUSE_REPORT_LEN];
                r[0] = it.m.buttons & 0x1F;
                r[1] = (uint8_t)(it.m.dx & 0xFF);
                r[2] = (uint8_t)((it.m.dx >> 8) & 0xFF);
                r[3] = (uint8_t)(it.m.dy & 0xFF);
                r[4] = (uint8_t)((it.m.dy >> 8) & 0xFF);
                r[5] = (uint8_t)(int8_t)it.m.wheel;
                if (ble_send_mouse(r)) s_sent++;
            }
        }
    }
}

// ---- parsing ----

static int split(char *line, char **tok, int max)
{
    int n = 0;
    char *save = NULL;
    for (char *t = strtok_r(line, " \t", &save); t && n < max; t = strtok_r(NULL, " \t", &save)) {
        tok[n++] = t;
    }
    return n;
}

static bool parse_long(const char *s, int base, long lo, long hi, long *out)
{
    char *end = NULL;
    long v = strtol(s, &end, base);
    if (end == s || *end != '\0' || v < lo || v > hi) {
        return false;
    }
    *out = v;
    return true;
}

static void cmd_mouse(char **tok, int n)
{
    long dx, dy, buttons, wheel;
    if (n != 5 || !parse_long(tok[1], 10, -32768, 32767, &dx) || !parse_long(tok[2], 10, -32768, 32767, &dy) ||
        !parse_long(tok[3], 10, 0, 31, &buttons) || !parse_long(tok[4], 10, -127, 127, &wheel)) {
        out_line("ERR bad M");
        return;
    }
    if (dx < -32767) dx = -32767;
    if (dy < -32767) dy = -32767;
    if (ble_state() != TW_BLE_CONNECTED) {
        return;
    }
    if (!queue_push_mouse(dx, dy, (uint8_t)buttons, wheel)) {
        out_line("ERR queue full");
    }
}

static void cmd_keyboard(char **tok, int n)
{
    if (n < 2 || n > 8) {
        out_line("ERR bad K");
        return;
    }
    item_t it = {.type = ITEM_KEYBOARD};
    long v;
    if (!parse_long(tok[1], 16, 0, 0xFF, &v)) {
        out_line("ERR bad K");
        return;
    }
    it.kb[0] = (uint8_t)v;
    for (int i = 2; i < n; i++) {
        if (!parse_long(tok[i], 16, 0, 0xFF, &v)) {
            out_line("ERR bad K");
            return;
        }
        it.kb[i] = (uint8_t)v;  // kb[1] is reserved, keys start at kb[2]
    }
    if (ble_state() != TW_BLE_CONNECTED) {
        return;
    }
    if (!queue_push(&it)) {
        out_line("ERR queue full");
    }
}

// "C <usage> <1|0>": one media key (Consumer page 0x0C usage, hex) pressed (1) or released (0). Firmware 0.5.0+.
// The report holds one usage, so a new press replaces a held key; releasing a key that is not the held one does
// nothing. R, a disconnect and a reconnect release it too.
static void cmd_consumer(char **tok, int n)
{
    long usage, down;
    if (n != 3 || !parse_long(tok[1], 16, 1, 0x3FF, &usage) || !parse_long(tok[2], 10, 0, 1, &down)) {
        out_line("ERR bad C");
        return;
    }
    if (ble_state() != TW_BLE_CONNECTED) {
        return;
    }
    item_t it = {.type = ITEM_CONSUMER};
    if (down) {
        s_consumer_held = (uint16_t)usage;
        it.consumer = (uint16_t)usage;
    } else if (s_consumer_held == (uint16_t)usage) {
        s_consumer_held = 0;
        it.consumer = 0;
    } else {
        return;
    }
    if (!queue_push(&it)) {
        out_line("ERR queue full");
    }
}

static void cmd_release(void)
{
    if (ble_state() != TW_BLE_CONNECTED) {
        return;
    }
    item_t kb = {.type = ITEM_KEYBOARD};
    item_t m = {.type = ITEM_MOUSE};
    queue_push(&kb);
    queue_push(&m);  // always a separate report so held buttons are released
    if (s_consumer_held != 0) {
        s_consumer_held = 0;
        item_t c = {.type = ITEM_CONSUMER};
        queue_push(&c);
    }
}

// "L <suffix>": stores the name suffix ("Twinput-<suffix>") and applies it; "L" alone returns to the default name.
// Firmware 0.5.0+. Replies "EVENT name=<full name>" then "OK", or "ERR bad name".
static void cmd_name(char **tok, int n)
{
    if (n > 2 || !ble_set_name_suffix(n == 2 ? tok[1] : NULL)) {
        out_line("ERR bad name");
        return;
    }
    link_event("name=%s", ble_device_name());
    out_line("OK");
}

static void handle_line(char *line)
{
    char *tok[10];
    int n = split(line, tok, 10);
    if (n == 0) {
        return;
    }
    if (strcmp(tok[0], "M") == 0) {
        cmd_mouse(tok, n);
    } else if (strcmp(tok[0], "K") == 0) {
        cmd_keyboard(tok, n);
    } else if (strcmp(tok[0], "R") == 0 && n == 1) {
        cmd_release();
    } else if (strcmp(tok[0], "C") == 0) {
        cmd_consumer(tok, n);
    } else if (strcmp(tok[0], "L") == 0) {
        cmd_name(tok, n);
    } else if (strcmp(tok[0], "S") == 0 && n == 1) {
        int iv = g_conn_interval * 125;  // 1.25 ms units → 0.01 ms
        char screen[48];
        companion_status(screen, sizeof(screen));
        out_line("STATUS proto=%d fw=%s chip=%s ble=%s bonds=%d queue=%d name=%s pairing=%s left=%d iocap=%u %s uptime=%lld reset=%d disc=%d auth=%d interval=%d.%02d sent=%lu ids=%d",
                 TW_PROTO_VERSION, TW_FW_VERSION, TW_CHIP, ble_state_name(ble_state()), ble_bond_count(), queue_count(),
                 ble_device_name(), ble_pairing_is_open() ? "open" : "closed", ble_pairing_seconds_left(), ble_io_cap(), screen,
                 esp_timer_get_time() / 1000000, (int)esp_reset_reason(), g_last_disconnect_reason,
                 g_last_auth_status, iv / 100, iv % 100, (unsigned long)s_sent, ble_bond_irk_count());
    } else if (strcmp(tok[0], "O") == 0 && n >= 2) {
        // Diagnostic: raw display controller commands, hex bytes.
        uint8_t c[7];
        int k = 0;
        long v;
        for (int i = 1; i < n && k < 7; i++) {
            if (!parse_long(tok[i], 16, 0, 0xFF, &v)) {
                k = -1;
                break;
            }
            c[k++] = (uint8_t)v;
        }
        out_line(k > 0 && display_raw(c, (size_t)k) ? "OK" : "ERR display");
    } else if (strcmp(tok[0], "N") == 0 && n == 2) {
        // Pairing answer: "N <6 digits>" (keyboard entry) or "N yes" / "N no" (numeric comparison).
        long passkey;
        bool ok;
        if (strcmp(tok[1], "yes") == 0 || strcmp(tok[1], "no") == 0) {
            ok = ble_pairing_confirm(strcmp(tok[1], "yes") == 0);
        } else if (parse_long(tok[1], 10, 0, 999999, &passkey)) {
            ok = ble_pairing_enter_passkey((uint32_t)passkey);
        } else {
            ok = false;
        }
        out_line(ok ? "OK" : "ERR nothing to answer");
    } else if (strcmp(tok[0], "I") == 0 && n == 2) {
        long cap;
        if (!parse_long(tok[1], 10, 0, 4, &cap)) {
            out_line("ERR bad I");
        } else {
            ble_set_io_cap((uint8_t)cap);
            out_line("OK");
        }
    } else if (strcmp(tok[0], "P") == 0 && n == 2) {
        long seconds;
        if (!parse_long(tok[1], 10, 0, 600, &seconds)) {
            out_line("ERR bad P");
        } else if (seconds == 0) {
            ble_pairing_close();
            out_line("OK");
        } else {
            ble_pairing_open((int)seconds);
            out_line("OK");
        }
    } else if (strcmp(tok[0], "B") == 0 && n == 1) {
        queue_clear();
        ble_forget_bonds();
        out_line("OK");
    } else {
        out_line("ERR unknown command");
    }
}

static void reader_task(void *arg)
{
    static char line[TW_LINE_MAX];
    int len = 0;
    bool overflow = false;
    uint8_t buf[64];
    for (;;) {
        int n = usb_serial_jtag_read_bytes(buf, sizeof(buf), portMAX_DELAY);
        for (int i = 0; i < n; i++) {
            char c = (char)buf[i];
            if (c == '\n') {
                if (overflow) {
                    out_line("ERR line too long");
                } else {
                    line[len] = '\0';
                    handle_line(line);
                }
                len = 0;
                overflow = false;
            } else if (c == '\r') {
                continue;
            } else if (len < TW_LINE_MAX - 1) {
                line[len++] = c;
            } else {
                overflow = true;
            }
        }
    }
}

// ---- public ----

void link_event(const char *fmt, ...)
{
    char buf[120];
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(buf, sizeof(buf), fmt, ap);
    va_end(ap);
    out_line("EVENT %s", buf);
}

void link_on_ble_state(tw_ble_state_t s)
{
    if (s != TW_BLE_CONNECTED) {
        queue_clear();
        s_consumer_held = 0;  // the phone releases everything when the link drops
    }
    out_line("EVENT ble=%s", ble_state_name(s));
}

void link_start(void)
{
    s_queue_lock = xSemaphoreCreateMutex();
    s_tx_lock = xSemaphoreCreateMutex();
    s_queue_ready = xSemaphoreCreateBinary();

    usb_serial_jtag_driver_config_t cfg = {
        .tx_buffer_size = 1024,
        .rx_buffer_size = 1024,
    };
    ESP_ERROR_CHECK(usb_serial_jtag_driver_install(&cfg));

    xTaskCreate(reader_task, "tw_reader", 4096, NULL, 6, NULL);
    xTaskCreate(sender_task, "tw_sender", 4096, NULL, 5, NULL);
    ESP_LOGI(TAG, "link ready");
}
