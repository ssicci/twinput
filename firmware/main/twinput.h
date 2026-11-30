// Shared declarations between the BLE HID side (main.c) and the USB serial link (link.c).
#pragma once

#include <stdbool.h>
#include <stdint.h>

#define TW_FW_VERSION "0.1.2"
#define TW_PROTO_VERSION 1

typedef enum {
    TW_BLE_OFF = 0,
    TW_BLE_ADVERTISING,
    TW_BLE_CONNECTED,
} tw_ble_state_t;

#define TW_KB_REPORT_LEN 8     // modifiers, reserved, 6 keys
#define TW_MOUSE_REPORT_LEN 6  // buttons, X (int16 LE), Y (int16 LE), wheel (int8)

// BLE side (main.c)
tw_ble_state_t ble_state(void);
const char *ble_state_name(tw_ble_state_t s);
int ble_bond_count(void);
void ble_forget_bonds(void);
// Both block until the report has gone to the controller. Return false when not connected or on error.
bool ble_send_keyboard(const uint8_t report[TW_KB_REPORT_LEN]);
bool ble_send_mouse(const uint8_t report[TW_MOUSE_REPORT_LEN]);

// USB serial link (link.c)
void link_start(void);
void link_on_ble_state(tw_ble_state_t s);
// Prints an unsolicited "EVENT <text>" line (diagnostics).
void link_event(const char *fmt, ...) __attribute__((format(printf, 1, 2)));

// Diagnostics shown in STATUS (main.c)
extern volatile int g_last_disconnect_reason;  // -1 = none yet
extern volatile int g_last_auth_status;        // -1 = none yet, 0 = success, else SMP failure reason
extern volatile int g_conn_interval;           // current BLE connection interval in 1.25 ms units, 0 = not connected
