// Status display for ESP32-C3 boards. One image serves two kinds of board:
// - with a 0.42" OLED (72 x 40, SSD1306-compatible, I2C 0x3C on GPIO5/GPIO6): the state as text, below;
// - without one: the state on the status LED, which differs by board and cannot be detected, so both are driven
//   (a pin with nothing on it does nothing): a WS2812 RGB LED on GPIO10 (ESP32-C3-Zero, same colours as the
//   S3 board, led.c) and a plain LED on GPIO8, active low (C3 SuperMini), which blinks the state, see led8_task.
// The OLED is probed at boot; if it does not answer, the LED is used. Same entry points as the S3's led.c.
//
//   name            the advertised name (top line)
//   Waiting         waiting for the paired phone
//   Pairing  57s    pairing window open
//   Type code       a new phone is pairing: type the number it shows on the PC
//   Connected       phone connected
//   Paired! / Failed for 2 s after a pairing

#include <stdio.h>
#include <string.h>

#include "driver/i2c_master.h"
#include "driver/ledc.h"
#include "esp_log.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

#include "twinput.h"

static const char *TAG = "oled";

#define OLED_SDA 5
#define OLED_SCL 6
#define OLED_ADDR 0x3C
#define OLED_W 72
#define OLED_H 40
#define OLED_PAGES (OLED_H / 8)
#define OLED_COL0 28  // the 72 visible columns sit at 28..99 of the controller's 128
#define COLS 12       // characters per line (6 px each)

// 5 x 7 font, ASCII 0x20-0x7E, one byte per column, bit 0 = top.
static const uint8_t FONT[95][5] = {
    {0x00, 0x00, 0x00, 0x00, 0x00}, {0x00, 0x00, 0x5F, 0x00, 0x00}, {0x00, 0x07, 0x00, 0x07, 0x00}, {0x14, 0x7F, 0x14, 0x7F, 0x14},
    {0x24, 0x2A, 0x7F, 0x2A, 0x12}, {0x23, 0x13, 0x08, 0x64, 0x62}, {0x36, 0x49, 0x55, 0x22, 0x50}, {0x00, 0x05, 0x03, 0x00, 0x00},
    {0x00, 0x1C, 0x22, 0x41, 0x00}, {0x00, 0x41, 0x22, 0x1C, 0x00}, {0x08, 0x2A, 0x1C, 0x2A, 0x08}, {0x08, 0x08, 0x3E, 0x08, 0x08},
    {0x00, 0x50, 0x30, 0x00, 0x00}, {0x08, 0x08, 0x08, 0x08, 0x08}, {0x00, 0x60, 0x60, 0x00, 0x00}, {0x20, 0x10, 0x08, 0x04, 0x02},
    {0x3E, 0x51, 0x49, 0x45, 0x3E}, {0x00, 0x42, 0x7F, 0x40, 0x00}, {0x42, 0x61, 0x51, 0x49, 0x46}, {0x21, 0x41, 0x45, 0x4B, 0x31},
    {0x18, 0x14, 0x12, 0x7F, 0x10}, {0x27, 0x45, 0x45, 0x45, 0x39}, {0x3C, 0x4A, 0x49, 0x49, 0x30}, {0x01, 0x71, 0x09, 0x05, 0x03},
    {0x36, 0x49, 0x49, 0x49, 0x36}, {0x06, 0x49, 0x49, 0x29, 0x1E}, {0x00, 0x36, 0x36, 0x00, 0x00}, {0x00, 0x56, 0x36, 0x00, 0x00},
    {0x08, 0x14, 0x22, 0x41, 0x00}, {0x14, 0x14, 0x14, 0x14, 0x14}, {0x00, 0x41, 0x22, 0x14, 0x08}, {0x02, 0x01, 0x51, 0x09, 0x06},
    {0x32, 0x49, 0x79, 0x41, 0x3E}, {0x7E, 0x11, 0x11, 0x11, 0x7E}, {0x7F, 0x49, 0x49, 0x49, 0x36}, {0x3E, 0x41, 0x41, 0x41, 0x22},
    {0x7F, 0x41, 0x41, 0x22, 0x1C}, {0x7F, 0x49, 0x49, 0x49, 0x41}, {0x7F, 0x09, 0x09, 0x01, 0x01}, {0x3E, 0x41, 0x41, 0x51, 0x32},
    {0x7F, 0x08, 0x08, 0x08, 0x7F}, {0x00, 0x41, 0x7F, 0x41, 0x00}, {0x20, 0x40, 0x41, 0x3F, 0x01}, {0x7F, 0x08, 0x14, 0x22, 0x41},
    {0x7F, 0x40, 0x40, 0x40, 0x40}, {0x7F, 0x02, 0x04, 0x02, 0x7F}, {0x7F, 0x04, 0x08, 0x10, 0x7F}, {0x3E, 0x41, 0x41, 0x41, 0x3E},
    {0x7F, 0x09, 0x09, 0x09, 0x06}, {0x3E, 0x41, 0x51, 0x21, 0x5E}, {0x7F, 0x09, 0x19, 0x29, 0x46}, {0x46, 0x49, 0x49, 0x49, 0x31},
    {0x01, 0x01, 0x7F, 0x01, 0x01}, {0x3F, 0x40, 0x40, 0x40, 0x3F}, {0x1F, 0x20, 0x40, 0x20, 0x1F}, {0x7F, 0x20, 0x18, 0x20, 0x7F},
    {0x63, 0x14, 0x08, 0x14, 0x63}, {0x03, 0x04, 0x78, 0x04, 0x03}, {0x61, 0x51, 0x49, 0x45, 0x43}, {0x00, 0x7F, 0x41, 0x41, 0x00},
    {0x02, 0x04, 0x08, 0x10, 0x20}, {0x00, 0x41, 0x41, 0x7F, 0x00}, {0x04, 0x02, 0x01, 0x02, 0x04}, {0x40, 0x40, 0x40, 0x40, 0x40},
    {0x00, 0x01, 0x02, 0x04, 0x00}, {0x20, 0x54, 0x54, 0x54, 0x78}, {0x7F, 0x48, 0x44, 0x44, 0x38}, {0x38, 0x44, 0x44, 0x44, 0x20},
    {0x38, 0x44, 0x44, 0x48, 0x7F}, {0x38, 0x54, 0x54, 0x54, 0x18}, {0x08, 0x7E, 0x09, 0x01, 0x02}, {0x08, 0x14, 0x54, 0x54, 0x3C},
    {0x7F, 0x08, 0x04, 0x04, 0x78}, {0x00, 0x44, 0x7D, 0x40, 0x00}, {0x20, 0x40, 0x44, 0x3D, 0x00}, {0x00, 0x7F, 0x10, 0x28, 0x44},
    {0x00, 0x41, 0x7F, 0x40, 0x00}, {0x7C, 0x04, 0x18, 0x04, 0x78}, {0x7C, 0x08, 0x04, 0x04, 0x78}, {0x38, 0x44, 0x44, 0x44, 0x38},
    {0x7C, 0x14, 0x14, 0x14, 0x08}, {0x08, 0x14, 0x14, 0x18, 0x7C}, {0x7C, 0x08, 0x04, 0x04, 0x08}, {0x48, 0x54, 0x54, 0x54, 0x20},
    {0x04, 0x3F, 0x44, 0x40, 0x20}, {0x3C, 0x40, 0x40, 0x20, 0x7C}, {0x1C, 0x20, 0x40, 0x20, 0x1C}, {0x3C, 0x40, 0x30, 0x40, 0x3C},
    {0x44, 0x28, 0x10, 0x28, 0x44}, {0x0C, 0x50, 0x50, 0x50, 0x3C}, {0x44, 0x64, 0x54, 0x4C, 0x44}, {0x00, 0x08, 0x36, 0x41, 0x00},
    {0x00, 0x00, 0x7F, 0x00, 0x00}, {0x00, 0x41, 0x36, 0x08, 0x00}, {0x08, 0x08, 0x2A, 0x1C, 0x08},
};

static i2c_master_dev_handle_t s_dev;
static uint8_t s_fb[OLED_PAGES][OLED_W];
static volatile int64_t s_flash_until_us;
static volatile bool s_flash_ok;

void led_flash_result(bool ok)
{
    s_flash_ok = ok;
    s_flash_until_us = esp_timer_get_time() + 2000000;
    led_rgb_flash(ok);  // harmless when the RGB LED is not running
}

static esp_err_t cmd(const uint8_t *c, size_t n);

// Diagnostic: raw controller commands from the serial port ("O <hex bytes>").
bool display_raw(const uint8_t *c, size_t n)
{
    return s_dev != NULL && n > 0 && n <= 7 && cmd(c, n) == ESP_OK;
}

static esp_err_t cmd(const uint8_t *c, size_t n)
{
    uint8_t buf[8] = {0x00};  // control byte: commands
    memcpy(buf + 1, c, n);
    return i2c_master_transmit(s_dev, buf, n + 1, 50);
}

#define CMD(...)                                \
    do {                                        \
        const uint8_t c_[] = {__VA_ARGS__};     \
        if (cmd(c_, sizeof(c_)) != ESP_OK) {    \
            return ESP_FAIL;                    \
        }                                       \
    } while (0)

static esp_err_t panel_init(void)
{
    CMD(0xAE);              // display off
    CMD(0xD5, 0x80);        // clock
    CMD(0xA8, OLED_H - 1);  // multiplex: 40 rows
    CMD(0xD3, 0x00);        // display offset
    CMD(0x40);              // start line 0
    CMD(0x8D, 0x14);        // charge pump on
    CMD(0x20, 0x00);        // horizontal addressing
    CMD(0xA1);              // segment remap
    CMD(0xC8);              // COM scan descending
    CMD(0xDA, 0x12);        // COM pins
    CMD(0xAD, 0x30);        // internal IREF (72x40 panels)
    CMD(0x81, 0x30);        // low contrast: the panel sits next to the user's screen and is on all day
    CMD(0xD9, 0xF1);        // precharge
    CMD(0xDB, 0x20);        // VCOMH
    CMD(0xA4);              // follow RAM
    CMD(0xA6);              // normal (not inverted)
    CMD(0xAF);              // display on
    return ESP_OK;
}

static esp_err_t flush(void)
{
    CMD(0x21, OLED_COL0, OLED_COL0 + OLED_W - 1);
    CMD(0x22, 0, OLED_PAGES - 1);
    static uint8_t buf[1 + OLED_W];
    buf[0] = 0x40;  // control byte: data
    for (int p = 0; p < OLED_PAGES; p++) {
        memcpy(buf + 1, s_fb[p], OLED_W);
        esp_err_t err = i2c_master_transmit(s_dev, buf, sizeof(buf), 50);
        if (err != ESP_OK) {
            return err;
        }
    }
    return ESP_OK;
}

static void text(int line, const char *s)
{
    memset(s_fb[line], 0, OLED_W);
    for (int i = 0; i < COLS && s[i]; i++) {
        unsigned char ch = (unsigned char)s[i];
        const uint8_t *g = (ch >= 0x20 && ch <= 0x7E) ? FONT[ch - 0x20] : FONT['?' - 0x20];
        memcpy(&s_fb[line][i * 6], g, 5);
    }
}

static void oled_task(void *arg)
{
    char lines[OLED_PAGES][COLS + 1];
    char shown[OLED_PAGES][COLS + 1];
    memset(shown, 0, sizeof(shown));
    for (;;) {
        memset(lines, 0, sizeof(lines));
        snprintf(lines[0], sizeof(lines[0]), "%s", ble_device_name());
        if (esp_timer_get_time() < s_flash_until_us) {
            snprintf(lines[2], sizeof(lines[2]), "%s", s_flash_ok ? "Paired!" : "Failed");
        } else if (ble_pairing_awaiting_answer()) {
            snprintf(lines[2], sizeof(lines[2]), "Type code");
            snprintf(lines[3], sizeof(lines[3]), "on the PC");
        } else if (ble_pairing_is_open()) {
            snprintf(lines[2], sizeof(lines[2]), "Pairing");
            snprintf(lines[3], sizeof(lines[3]), "%ds left", ble_pairing_seconds_left());
        } else if (ble_state() == TW_BLE_CONNECTED) {
            snprintf(lines[2], sizeof(lines[2]), "Connected");
        } else {
            snprintf(lines[2], sizeof(lines[2]), "Waiting");
            snprintf(lines[3], sizeof(lines[3]), "for phone");
        }
        snprintf(lines[4], sizeof(lines[4]), "fw %s", TW_FW_VERSION);

        if (memcmp(lines, shown, sizeof(lines)) != 0) {
            for (int i = 0; i < OLED_PAGES; i++) {
                text(i, lines[i]);
            }
            if (flush() == ESP_OK) {
                memcpy(shown, lines, sizeof(shown));
            }
        }
        vTaskDelay(pdMS_TO_TICKS(200));
    }
}

// ---- boards without the OLED: onboard LED on GPIO8 ----

#define LED8_GPIO 8
#define LED8_DIM 40     // of 1023: steady "connected" glow
#define LED8_FULL 1023

static void led8_set(uint32_t duty)
{
    static uint32_t last = UINT32_MAX;
    if (duty == last) {
        return;
    }
    last = duty;
    ledc_set_duty(LEDC_LOW_SPEED_MODE, LEDC_CHANNEL_0, duty);
    ledc_update_duty(LEDC_LOW_SPEED_MODE, LEDC_CHANNEL_0);
}

// true during on_ms of every period_ms (from phase_ms)
static bool led8_on(int period_ms, int phase_ms, int on_ms)
{
    int t = (int)((esp_timer_get_time() / 1000) % period_ms);
    return t >= phase_ms && t < phase_ms + on_ms;
}

static void led8_task(void *arg)
{
    for (;;) {
        uint32_t duty;
        if (esp_timer_get_time() < s_flash_until_us) {
            duty = s_flash_ok ? LED8_FULL : (led8_on(200, 0, 100) ? LED8_FULL : 0);   // success: on; failure: very fast blink
        } else if (ble_pairing_awaiting_answer()) {
            duty = (led8_on(1000, 0, 100) || led8_on(1000, 200, 100)) ? LED8_FULL : 0;  // double blink: type the code
        } else if (ble_pairing_is_open()) {
            duty = led8_on(400, 0, 200) ? LED8_FULL : 0;                                // fast blink: pairing open
        } else if (ble_state() == TW_BLE_CONNECTED) {
            duty = LED8_DIM;                                                             // dim, steady: connected
        } else {
            duty = led8_on(2000, 0, 100) ? LED8_FULL : 0;                                // short blink every 2 s: waiting
        }
        led8_set(duty);
        vTaskDelay(pdMS_TO_TICKS(25));
    }
}

static void led8_start(void)
{
    ledc_timer_config_t timer = {
        .speed_mode = LEDC_LOW_SPEED_MODE,
        .duty_resolution = LEDC_TIMER_10_BIT,
        .timer_num = LEDC_TIMER_0,
        .freq_hz = 5000,
        .clk_cfg = LEDC_AUTO_CLK,
    };
    ledc_channel_config_t ch = {
        .gpio_num = LED8_GPIO,
        .speed_mode = LEDC_LOW_SPEED_MODE,
        .channel = LEDC_CHANNEL_0,
        .timer_sel = LEDC_TIMER_0,
        .duty = 0,
        .flags.output_invert = 1,  // the LED is wired to 3.3 V: low = on
    };
    if (ledc_timer_config(&timer) != ESP_OK || ledc_channel_config(&ch) != ESP_OK) {
        ESP_LOGE(TAG, "LED init failed");
        return;
    }
    link_event("display=led");
    xTaskCreate(led8_task, "tw_led8", 2048, NULL, 2, NULL);
}

void led_start(void)
{
    i2c_master_bus_config_t bus_cfg = {
        .i2c_port = I2C_NUM_0,
        .sda_io_num = OLED_SDA,
        .scl_io_num = OLED_SCL,
        .clk_source = I2C_CLK_SRC_DEFAULT,
        .glitch_ignore_cnt = 7,
        .flags.enable_internal_pullup = true,
    };
    i2c_master_bus_handle_t bus;
    if (i2c_new_master_bus(&bus_cfg, &bus) != ESP_OK) {
        ESP_LOGE(TAG, "I2C bus failed");
        led_rgb_start(10);
        led8_start();
        return;
    }
    i2c_device_config_t dev_cfg = {
        .dev_addr_length = I2C_ADDR_BIT_LEN_7,
        .device_address = OLED_ADDR,
        .scl_speed_hz = 400000,
    };
    // Probe before talking to it: a board without the OLED has nothing at 0x3C.
    if (i2c_master_probe(bus, OLED_ADDR, 50) != ESP_OK || i2c_master_bus_add_device(bus, &dev_cfg, &s_dev) != ESP_OK ||
        panel_init() != ESP_OK) {
        ESP_LOGI(TAG, "no OLED: using the status LEDs (WS2812 on GPIO10, plain on GPIO%d)", LED8_GPIO);
        if (s_dev != NULL) {
            i2c_master_bus_rm_device(s_dev);
            s_dev = NULL;
        }
        i2c_del_master_bus(bus);  // frees GPIO5/6 again
        led_rgb_start(10);
        led8_start();
        return;
    }
    memset(s_fb, 0, sizeof(s_fb));
    flush();
    link_event("display=oled");
    xTaskCreate(oled_task, "tw_oled", 3072, NULL, 2, NULL);
}
