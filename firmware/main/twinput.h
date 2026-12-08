// Shared declarations between the BLE HID side (main.c) and the USB serial link (link.c).
#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "esp_gatts_api.h"
#include "sdkconfig.h"

#define TW_FW_VERSION "0.6.0"

// The chip, reported in STATUS (chip=) so the PC can pick the matching firmware image for updates.
#if CONFIG_IDF_TARGET_ESP32C3
#define TW_CHIP "esp32c3"
#else
#define TW_CHIP "esp32s3"
#endif
#define TW_PROTO_VERSION 1

typedef enum {
    TW_BLE_OFF = 0,
    TW_BLE_ADVERTISING,
    TW_BLE_CONNECTED,
} tw_ble_state_t;

#define TW_KB_REPORT_LEN 8     // modifiers, reserved, 6 keys
#define TW_MOUSE_REPORT_LEN 6  // buttons, X (int16 LE), Y (int16 LE), wheel (int8)
#define TW_CONSUMER_REPORT_LEN 2  // one Consumer page usage (uint16 LE), 0 = none (firmware 0.5.0+)

// Dongle name: TW_NAME_PREFIX + a suffix of 1-TW_NAME_SUFFIX_MAX ASCII letters, digits, '-' or '_' (firmware 0.5.0+).
#define TW_NAME_PREFIX "Twinput-"
#define TW_NAME_SUFFIX_MAX 12
#define TW_NAME_MAX (sizeof(TW_NAME_PREFIX) - 1 + TW_NAME_SUFFIX_MAX)  // 20

// BLE side (main.c)
tw_ble_state_t ble_state(void);
const char *ble_state_name(tw_ble_state_t s);
int ble_bond_count(void);
int ble_bond_irk_count(void);  // bonds holding the phone's identity key (IRK)
void ble_forget_bonds(void);
// The advertised Bluetooth name: "Twinput-" + the user's suffix (NVS), or by default the last 4 hex digits of the
// Bluetooth address, e.g. "Twinput-3F2A".
const char *ble_device_name(void);
// True when the suffix is 1-TW_NAME_SUFFIX_MAX ASCII letters, digits, '-' or '_'.
bool ble_name_suffix_valid(const char *suffix);
// Stores the suffix in NVS and applies the new name at once (GAP name, advertisement, scan response).
// NULL or "" clears the stored suffix (back to the default name). False when invalid or NVS fails (nothing changes).
bool ble_set_name_suffix(const char *suffix);
// New phones may pair only while pairing is open (passkey entry, MITM-protected). Bonded phones always reconnect.
void ble_pairing_open(int seconds);
void ble_pairing_close(void);
bool ble_pairing_is_open(void);
int ble_pairing_seconds_left(void);
// Answers for the other pairing methods (selected by the IO capability, see ble_set_io_cap):
// KeyboardOnly: the phone shows a passkey and the user types it on the PC; DisplayYesNo: numeric comparison.
bool ble_pairing_enter_passkey(uint32_t passkey);
bool ble_pairing_confirm(bool same);
// True while a new phone waits for the PC's answer (passkey typed on the PC, or a comparison).
bool ble_pairing_awaiting_answer(void);
// Diagnostic: the IO capability used for new pairings (0 DisplayOnly, 1 DisplayYesNo, 2 KeyboardOnly,
// 3 NoInputNoOutput, 4 KeyboardDisplay). Not stored; resets to DisplayOnly at boot.
void ble_set_io_cap(uint8_t io_cap);
uint8_t ble_io_cap(void);
// Both block until the report has gone to the controller. Return false when not connected or on error.
bool ble_send_keyboard(const uint8_t report[TW_KB_REPORT_LEN]);
bool ble_send_mouse(const uint8_t report[TW_MOUSE_REPORT_LEN]);
bool ble_send_consumer(uint16_t usage);

// USB serial link (link.c)
void link_start(void);

// Companion service (companion.c): screen size, rotation, fold state and model from the phone app.
void companion_register(void);
void companion_reset(void);
void companion_on_encrypted(const uint8_t *bda);
bool companion_gatts_event(esp_gatts_cb_event_t event, esp_gatt_if_t gatts_if, esp_ble_gatts_cb_param_t *param);
int companion_status(char *buf, size_t size);

// Status LED (led.c)
void led_start(void);
void led_flash_result(bool ok);
bool display_raw(const uint8_t *c, size_t n);
// WS2812 status LED (led.c), shared by the S3 board and the ESP32-C3-Zero.
bool led_rgb_start(int gpio);
void led_rgb_flash(bool ok);
void link_on_ble_state(tw_ble_state_t s);
// Prints an unsolicited "EVENT <text>" line (diagnostics).
void link_event(const char *fmt, ...) __attribute__((format(printf, 1, 2)));

// Diagnostics shown in STATUS (main.c)
extern volatile int g_last_disconnect_reason;  // -1 = none yet
extern volatile int g_last_auth_status;        // -1 = none yet, 0 = success, else SMP failure reason
extern volatile int g_conn_interval;           // current BLE connection interval in 1.25 ms units, 0 = not connected
