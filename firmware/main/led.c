// Status LED on a WS2812 RGB LED: the ESP32-S3-Zero's on GPIO21, the ESP32-C3-Zero's on GPIO10 (C3 boards
// without the OLED; oled.c starts it with led_rgb_start).
//
//   amber, slow blink     waiting for the paired phone (advertising, or Bluetooth off)
//   blue, fast blink      pairing window open
//   purple, fast blink    a new phone is pairing: type the passkey it shows on the PC
//   green, dim, steady    phone connected
//   green / red, 2 s      pairing succeeded / failed

#include "esp_log.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "led_strip.h"

#include "twinput.h"

static const char *TAG = "led";

#define TICK_MS 50

typedef struct {
    uint8_t r, g, b;
} rgb_t;

// Kept low: the LED sits next to the user's screen.
static const rgb_t AMBER = {24, 10, 0};
static const rgb_t BLUE = {0, 0, 32};
static const rgb_t PURPLE = {20, 0, 28};
static const rgb_t GREEN_DIM = {0, 6, 0};
static const rgb_t GREEN = {0, 40, 0};
static const rgb_t RED = {40, 0, 0};
static const rgb_t OFF = {0, 0, 0};

static led_strip_handle_t s_strip;
static volatile int64_t s_flash_until_us;
static volatile rgb_t s_flash_color;

void led_rgb_flash(bool ok)
{
    s_flash_color = ok ? GREEN : RED;
    s_flash_until_us = esp_timer_get_time() + 2000000;
}

static void show(rgb_t c)
{
    static rgb_t last = {1, 1, 1};
    if (c.r == last.r && c.g == last.g && c.b == last.b) {
        return;
    }
    last = c;
    led_strip_set_pixel(s_strip, 0, c.r, c.g, c.b);
    led_strip_refresh(s_strip);
}

// on_ms of every period_ms
static bool blink(int period_ms, int on_ms)
{
    return (esp_timer_get_time() / 1000) % period_ms < on_ms;
}

static void led_task(void *arg)
{
    for (;;) {
        rgb_t c;
        if (esp_timer_get_time() < s_flash_until_us) {
            c = s_flash_color;
        } else if (ble_pairing_awaiting_answer()) {
            c = blink(400, 200) ? PURPLE : OFF;
        } else if (ble_pairing_is_open()) {
            c = blink(400, 200) ? BLUE : OFF;
        } else if (ble_state() == TW_BLE_CONNECTED) {
            c = GREEN_DIM;
        } else {
            c = blink(2000, 150) ? AMBER : OFF;
        }
        show(c);
        vTaskDelay(pdMS_TO_TICKS(TICK_MS));
    }
}

bool led_rgb_start(int gpio)
{
    led_strip_config_t strip_config = {
        .strip_gpio_num = gpio,
        .max_leds = 1,
        .led_model = LED_MODEL_WS2812,
        .color_component_format = LED_STRIP_COLOR_COMPONENT_FMT_GRB,  // checked on the board: RGB showed red for green
    };
    led_strip_rmt_config_t rmt_config = {
        .resolution_hz = 10 * 1000 * 1000,
    };
    esp_err_t err = led_strip_new_rmt_device(&strip_config, &rmt_config, &s_strip);
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "LED init failed: %d", err);  // the dongle works without it
        return false;
    }
    led_strip_clear(s_strip);
    xTaskCreate(led_task, "tw_led", 3072, NULL, 2, NULL);
    return true;
}

#if CONFIG_IDF_TARGET_ESP32S3
// The S3 board: only the RGB LED. (C3 boards: oled.c provides these.)
void led_flash_result(bool ok)
{
    led_rgb_flash(ok);
}

bool display_raw(const uint8_t *c, size_t n)
{
    return false;  // no display
}

void led_start(void)
{
    led_rgb_start(21);
}
#endif
