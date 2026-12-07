// Twinput dongle: BLE HID (HID over GATT) keyboard + mouse driven over USB serial.
// Protocol: docs/dongle.md

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "esp_bt.h"
#include "esp_bt_main.h"
#include "esp_gap_ble_api.h"
#include "esp_gatts_api.h"
#include "esp_hid_common.h"
#include "esp_hidd.h"
#include "esp_hidd_gatts.h"
#include "esp_log.h"
#include "esp_mac.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/semphr.h"
#include "freertos/task.h"
#include "nvs.h"
#include "nvs_flash.h"

#include "twinput.h"

static const char *TAG = "twinput";

#define REPORT_ID_KEYBOARD 1
#define REPORT_ID_MOUSE 2
#define REPORT_ID_CONSUMER 3  // firmware 0.5.0+

static const uint8_t s_report_map[] = {
    // Keyboard, report ID 1
    0x05, 0x01,        // Usage Page (Generic Desktop)
    0x09, 0x06,        // Usage (Keyboard)
    0xA1, 0x01,        // Collection (Application)
    0x85, REPORT_ID_KEYBOARD,
    0x05, 0x07,        //   Usage Page (Keyboard/Keypad)
    0x19, 0xE0,        //   Usage Minimum (LeftControl)
    0x29, 0xE7,        //   Usage Maximum (Right GUI)
    0x15, 0x00,        //   Logical Minimum (0)
    0x25, 0x01,        //   Logical Maximum (1)
    0x75, 0x01,        //   Report Size (1)
    0x95, 0x08,        //   Report Count (8)
    0x81, 0x02,        //   Input (Data, Var, Abs) - modifiers
    0x95, 0x01,        //   Report Count (1)
    0x75, 0x08,        //   Report Size (8)
    0x81, 0x01,        //   Input (Const) - reserved
    0x95, 0x05,        //   Report Count (5)
    0x75, 0x01,        //   Report Size (1)
    0x05, 0x08,        //   Usage Page (LEDs)
    0x19, 0x01,        //   Usage Minimum (Num Lock)
    0x29, 0x05,        //   Usage Maximum (Kana)
    0x91, 0x02,        //   Output (Data, Var, Abs) - LEDs
    0x95, 0x01,        //   Report Count (1)
    0x75, 0x03,        //   Report Size (3)
    0x91, 0x01,        //   Output (Const) - padding
    0x95, 0x06,        //   Report Count (6)
    0x75, 0x08,        //   Report Size (8)
    0x15, 0x00,        //   Logical Minimum (0)
    0x26, 0xFF, 0x00,  //   Logical Maximum (255)
    0x05, 0x07,        //   Usage Page (Keyboard/Keypad)
    0x19, 0x00,        //   Usage Minimum (0)
    0x29, 0xFF,        //   Usage Maximum (255)
    0x81, 0x00,        //   Input (Data, Array) - keys
    0xC0,              // End Collection

    // Mouse, report ID 2
    0x05, 0x01,        // Usage Page (Generic Desktop)
    0x09, 0x02,        // Usage (Mouse)
    0xA1, 0x01,        // Collection (Application)
    0x85, REPORT_ID_MOUSE,
    0x09, 0x01,        //   Usage (Pointer)
    0xA1, 0x00,        //   Collection (Physical)
    0x05, 0x09,        //     Usage Page (Buttons)
    0x19, 0x01,        //     Usage Minimum (1)
    0x29, 0x05,        //     Usage Maximum (5)
    0x15, 0x00,        //     Logical Minimum (0)
    0x25, 0x01,        //     Logical Maximum (1)
    0x95, 0x05,        //     Report Count (5)
    0x75, 0x01,        //     Report Size (1)
    0x81, 0x02,        //     Input (Data, Var, Abs) - buttons
    0x95, 0x01,        //     Report Count (1)
    0x75, 0x03,        //     Report Size (3)
    0x81, 0x01,        //     Input (Const) - padding
    0x05, 0x01,        //     Usage Page (Generic Desktop)
    0x09, 0x30,        //     Usage (X)
    0x09, 0x31,        //     Usage (Y)
    0x16, 0x01, 0x80,  //     Logical Minimum (-32767)
    0x26, 0xFF, 0x7F,  //     Logical Maximum (32767)
    0x75, 0x10,        //     Report Size (16)
    0x95, 0x02,        //     Report Count (2)
    0x81, 0x06,        //     Input (Data, Var, Rel) - X, Y
    0x09, 0x38,        //     Usage (Wheel)
    0x15, 0x81,        //     Logical Minimum (-127)
    0x25, 0x7F,        //     Logical Maximum (127)
    0x75, 0x08,        //     Report Size (8)
    0x95, 0x01,        //     Report Count (1)
    0x81, 0x06,        //     Input (Data, Var, Rel) - wheel
    0xC0,              //   End Collection
    0xC0,              // End Collection

    // Consumer Control (media keys), report ID 3, firmware 0.5.0+: one 16-bit usage, 0 = nothing pressed.
    // The common layout of Bluetooth keyboards' media keys; Android and iOS both take it.
    0x05, 0x0C,        // Usage Page (Consumer)
    0x09, 0x01,        // Usage (Consumer Control)
    0xA1, 0x01,        // Collection (Application)
    0x85, REPORT_ID_CONSUMER,
    0x15, 0x00,        //   Logical Minimum (0)
    0x26, 0xFF, 0x03,  //   Logical Maximum (0x3FF)
    0x19, 0x00,        //   Usage Minimum (0)
    0x2A, 0xFF, 0x03,  //   Usage Maximum (0x3FF)
    0x75, 0x10,        //   Report Size (16)
    0x95, 0x01,        //   Report Count (1)
    0x81, 0x00,        //   Input (Data, Array, Abs) - usage
    0xC0,              // End Collection
};

static esp_hid_raw_report_map_t s_report_maps[] = {
    {.data = s_report_map, .len = sizeof(s_report_map)},
};

static esp_hid_device_config_t s_hid_config = {
    .vendor_id = 0x0000,  // no USB-IF ids claimed; only shown in the Device Information service
    .product_id = 0x0000,
    .version = 0x0100,
    .device_name = "Twinput",  // replaced by s_name in ble_init
    .manufacturer_name = "Twinput",
    .serial_number = "0",
    .report_maps = s_report_maps,
    .report_maps_len = 1,
};

static esp_hidd_dev_t *s_hid_dev;
static volatile tw_ble_state_t s_state = TW_BLE_OFF;
volatile int g_last_disconnect_reason = -1;
volatile int g_last_auth_status = -1;
volatile int g_conn_interval = 0;

// Shortest connection interval Android accepts is 7.5 ms (6 units). Each interval carries at most one merged mouse
// report, so the interval is the cursor's frame time on the phone.
#define CONN_INT_MIN 6   // 7.5 ms
#define CONN_INT_MAX 8   // 10 ms

static void request_fast_interval(const uint8_t *bda)
{
    esp_ble_conn_update_params_t cp = {0};
    memcpy(cp.bda, bda, sizeof(esp_bd_addr_t));
    cp.min_int = CONN_INT_MIN;
    cp.max_int = CONN_INT_MAX;
    cp.latency = 0;
    cp.timeout = 400;    // 4 s
    esp_ble_gap_update_conn_params(&cp);
}

static esp_ble_adv_params_t s_adv_params = {
    .adv_int_min = 0x20,  // 20 ms
    .adv_int_max = 0x30,  // 30 ms
    .adv_type = ADV_TYPE_IND,
    .own_addr_type = BLE_ADDR_TYPE_PUBLIC,
    .channel_map = ADV_CHNL_ALL,
    .adv_filter_policy = ADV_FILTER_ALLOW_SCAN_ANY_CON_ANY,
};

// ---- name, advertising and pairing window ----

// "Twinput-" + suffix (firmware 0.5.0+; 0.2.2-0.4.3 used "Twinput" on every dongle). The suffix is the user's choice
// stored in NVS, or by default the last 4 hex digits of the Bluetooth address. At most TW_NAME_MAX characters.
static char s_name[TW_NAME_MAX + 1] = "Twinput";

#define NVS_NAMESPACE "twinput"     // shared with companion.c
#define NVS_KEY_NAME_SUFFIX "name_sfx"

static volatile bool s_link_up;    // GATT connection up
static volatile bool s_encrypted;  // that connection is encrypted (bonded phone or a just-finished pairing)

static volatile uint8_t s_io_cap = ESP_IO_CAP_IN;  // keyboard entry, see ble_init
static esp_bd_addr_t s_answer_bda;          // the phone waiting for a passkey or a comparison answer
static volatile bool s_awaiting_passkey, s_awaiting_compare;
static volatile bool s_pairing_attempt;   // a pairing (not a bonded reconnect) is under way in the open window
static volatile int64_t s_pairing_deadline_us;
static esp_timer_handle_t s_pairing_timer;

const char *ble_device_name(void)
{
    return s_name;
}

bool ble_name_suffix_valid(const char *suffix)
{
    if (!suffix) {
        return false;
    }
    size_t n = strlen(suffix);
    if (n < 1 || n > TW_NAME_SUFFIX_MAX) {
        return false;
    }
    for (size_t i = 0; i < n; i++) {
        char c = suffix[i];
        bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
        if (!ok) {
            return false;
        }
    }
    return true;
}

// Builds s_name from the suffix stored in NVS, or the default "Twinput-XXXX" (last 4 hex digits of the BT address).
static void load_name(void)
{
    char suffix[TW_NAME_SUFFIX_MAX + 1] = {0};
    nvs_handle_t h;
    if (nvs_open(NVS_NAMESPACE, NVS_READONLY, &h) == ESP_OK) {
        size_t len = sizeof(suffix);
        if (nvs_get_str(h, NVS_KEY_NAME_SUFFIX, suffix, &len) != ESP_OK || !ble_name_suffix_valid(suffix)) {
            suffix[0] = '\0';
        }
        nvs_close(h);
    }
    if (suffix[0] == '\0') {
        uint8_t mac[6] = {0};
        esp_read_mac(mac, ESP_MAC_BT);
        snprintf(suffix, sizeof(suffix), "%02X%02X", mac[4], mac[5]);
    }
    snprintf(s_name, sizeof(s_name), "%s%s", TW_NAME_PREFIX, suffix);
}

// Closed: no "discoverable" flag, so phones do not list the dongle as a new device; bonded phones still reconnect.
// Open: general discoverable, listed by the phone's Bluetooth settings under its name.
// Advertising data (firmware 0.4.2, an iPhone did not list 0.4.1 while a Galaxy Fold7 did): flags, appearance, HID
// service, TX power, name. The Peripheral Preferred Connection Interval field (7.5-15 ms) is no longer advertised: it
// breaks Apple's accessory rules for connection parameters (min >= 15 ms, or 11.25 ms for HID; max >= min + 15 ms).
// The fast interval is still requested after connecting (request_fast_interval), so Android behaves as before.
// TX power is advertised as Apple's guidelines recommend; the full name is in the scan response (see config_scan_rsp).
// Firmware 0.5.0 builds the data itself (raw): the fixed fields take 14 of the 31 bytes, so a name longer than 15
// characters goes into the advertisement as a Shortened Local Name (its first 15 characters) and in full only in the
// scan response. Bluedroid's own builder would truncate the name too, but its field order is not under our control.
#define ADV_MAX 31

// Appends one AD structure (length, type, data). Returns the new length, or -1 when it does not fit.
static int ad_put(uint8_t *buf, int pos, uint8_t type, const void *data, int len)
{
    if (pos < 0 || len < 0 || pos + 2 + len > ADV_MAX) {
        return -1;
    }
    buf[pos++] = (uint8_t)(len + 1);
    buf[pos++] = type;
    memcpy(buf + pos, data, len);
    return pos + len;
}

// Advertising TX power in dBm. ESP32-S3 power levels run from -24 dBm (level 0) in 3 dB steps.
static int8_t adv_tx_power_dbm(void)
{
    int level = (int)esp_ble_tx_power_get(ESP_BLE_PWR_TYPE_ADV);
    if (level < 0) {
        level = 0;
    }
    if (level > 15) {
        level = 15;
    }
    return (int8_t)(level * 3 - 24);
}

static void config_adv(bool discoverable)
{
    uint8_t adv[ADV_MAX];
    int n = 0;
    uint8_t flags = (discoverable ? ESP_BLE_ADV_FLAG_GEN_DISC : 0) | ESP_BLE_ADV_FLAG_BREDR_NOT_SPT;
    n = ad_put(adv, n, ESP_BLE_AD_TYPE_FLAG, &flags, 1);
    const uint8_t appearance[2] = {ESP_HID_APPEARANCE_KEYBOARD & 0xFF, (ESP_HID_APPEARANCE_KEYBOARD >> 8) & 0xFF};
    n = ad_put(adv, n, ESP_BLE_AD_TYPE_APPEARANCE, appearance, sizeof(appearance));
    const uint8_t hid_uuid[2] = {0x12, 0x18};  // HID service 0x1812, little-endian
    n = ad_put(adv, n, ESP_BLE_AD_TYPE_16SRV_CMPL, hid_uuid, sizeof(hid_uuid));
    int8_t tx = adv_tx_power_dbm();
    n = ad_put(adv, n, ESP_BLE_AD_TYPE_TX_PWR, &tx, 1);
    if (n < 0) {
        ESP_LOGE(TAG, "advertising data too long");
        return;
    }
    int name_len = (int)strlen(s_name);
    int room = ADV_MAX - n - 2;
    if (name_len <= room) {
        n = ad_put(adv, n, ESP_BLE_AD_TYPE_NAME_CMPL, s_name, name_len);
    } else if (room > 0) {
        n = ad_put(adv, n, ESP_BLE_AD_TYPE_NAME_SHORT, s_name, room);
    }
    if (n < 0) {
        ESP_LOGE(TAG, "advertising data too long");
        return;
    }
    esp_err_t err = esp_ble_gap_config_adv_data_raw(adv, (uint32_t)n);
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "config_adv_data_raw failed: %d", err);
    }
}

// Scan response: the full name (up to 22 of 31 bytes). iOS scans actively and an empty scan response (0.4.1) is one
// of the differences from the accessories it lists; it does not change what Android shows.
static void config_scan_rsp(void)
{
    uint8_t rsp[ADV_MAX];
    int n = ad_put(rsp, 0, ESP_BLE_AD_TYPE_NAME_CMPL, s_name, (int)strlen(s_name));
    if (n < 0) {
        ESP_LOGE(TAG, "scan response too long");
        return;
    }
    esp_err_t err = esp_ble_gap_config_scan_rsp_data_raw(rsp, (uint32_t)n);
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "config scan response failed: %d", err);
    }
}

static volatile bool s_pairing_open;

// The new name goes to the GAP Device Name characteristic, the advertisement and the scan response at once. The
// controller sends new advertising data from the next advertising event (opening and closing pairing relies on the
// same), so advertising does not need to stop. A connected phone sees the new name the next time it reads it.
bool ble_set_name_suffix(const char *suffix)
{
    bool clear = suffix == NULL || suffix[0] == '\0';
    if (!clear && !ble_name_suffix_valid(suffix)) {
        return false;
    }
    nvs_handle_t h;
    if (nvs_open(NVS_NAMESPACE, NVS_READWRITE, &h) != ESP_OK) {
        return false;
    }
    esp_err_t err = clear ? nvs_erase_key(h, NVS_KEY_NAME_SUFFIX) : nvs_set_str(h, NVS_KEY_NAME_SUFFIX, suffix);
    if (err == ESP_ERR_NVS_NOT_FOUND) {
        err = ESP_OK;  // clearing a suffix that was never set
    }
    if (err == ESP_OK) {
        err = nvs_commit(h);
    }
    nvs_close(h);
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "storing the name failed: %d", err);
        return false;
    }
    load_name();
    esp_ble_gap_set_device_name(s_name);
    config_adv(s_pairing_open);
    config_scan_rsp();
    ESP_LOGI(TAG, "name=%s", s_name);
    return true;
}

bool ble_pairing_is_open(void)
{
    return s_pairing_open;
}

int ble_pairing_seconds_left(void)
{
    if (!s_pairing_open) {
        return 0;
    }
    int64_t left = (s_pairing_deadline_us - esp_timer_get_time()) / 1000000;
    return left < 0 ? 0 : (int)left;
}

void ble_pairing_close(void)
{
    if (!s_pairing_open) {
        return;
    }
    s_pairing_open = false;
    s_pairing_attempt = false;
    s_awaiting_passkey = false;
    s_awaiting_compare = false;
    esp_timer_stop(s_pairing_timer);
    config_adv(false);
    link_event("pairing=closed");
}

bool ble_pairing_awaiting_answer(void)
{
    return s_awaiting_passkey || s_awaiting_compare;
}

uint8_t ble_io_cap(void)
{
    return s_io_cap;
}

void ble_set_io_cap(uint8_t io_cap)
{
    if (io_cap > ESP_IO_CAP_KBDISP) {
        return;
    }
    s_io_cap = io_cap;
    esp_ble_io_cap_t v = io_cap;
    esp_ble_gap_set_security_param(ESP_BLE_SM_IOCAP_MODE, &v, 1);
    link_event("iocap=%u", io_cap);
}

bool ble_pairing_enter_passkey(uint32_t passkey)
{
    if (!s_awaiting_passkey) {
        return false;
    }
    s_awaiting_passkey = false;
    return esp_ble_passkey_reply(s_answer_bda, true, passkey) == ESP_OK;
}

bool ble_pairing_confirm(bool same)
{
    if (!s_awaiting_compare) {
        return false;
    }
    s_awaiting_compare = false;
    return esp_ble_confirm_reply(s_answer_bda, same) == ESP_OK;
}

static void pairing_timer_cb(void *arg)
{
    ble_pairing_close();
}

void ble_pairing_open(int seconds)
{
    esp_timer_stop(s_pairing_timer);
    s_pairing_deadline_us = esp_timer_get_time() + (int64_t)seconds * 1000000;
    s_pairing_attempt = false;
    s_pairing_open = true;
    esp_timer_start_once(s_pairing_timer, (uint64_t)seconds * 1000000);
    config_adv(true);
    link_event("pairing=open seconds=%d", seconds);
}

// Looks the address up in the bond list (bda NULL: none). *irks gets the number of bonds that hold the phone's identity
// key (IRK), without which a phone's changing private address cannot be recognised.
static bool bond_lookup(const uint8_t *bda, int *irks)
{
    if (irks) {
        *irks = 0;
    }
    int n = esp_ble_get_bond_device_num();
    if (n <= 0) {
        return false;
    }
    esp_ble_bond_dev_t *list = calloc(n, sizeof(esp_ble_bond_dev_t));
    if (!list) {
        return false;
    }
    bool found = false;
    if (esp_ble_get_bond_device_list(&n, list) == ESP_OK) {
        for (int i = 0; i < n; i++) {
            if (bda && memcmp(list[i].bd_addr, bda, sizeof(esp_bd_addr_t)) == 0) {
                found = true;
            }
            if (irks && (list[i].bond_key.key_mask & ESP_BLE_ID_KEY_MASK)) {
                (*irks)++;
            }
        }
    }
    free(list);
    return found;
}

static bool is_bonded(const uint8_t *bda)
{
    return bond_lookup(bda, NULL);
}

int ble_bond_irk_count(void)
{
    int irks;
    bond_lookup(NULL, &irks);
    return irks;
}

// Address kind for diagnostics (the address itself is not printed: logs get shared).
static const char *addr_kind(const uint8_t *bda, esp_ble_addr_type_t type)
{
    if (type == BLE_ADDR_TYPE_PUBLIC || type == BLE_ADDR_TYPE_RPA_PUBLIC) {
        return type == BLE_ADDR_TYPE_PUBLIC ? "public" : "resolved-public";
    }
    if (type == BLE_ADDR_TYPE_RPA_RANDOM) {
        return "resolved-random";
    }
    switch (bda[0] >> 6) {
    case 3: return "random-static";
    case 1: return "rpa";
    case 0: return "random-nrpa";
    default: return "random";
    }
}

// ---- re-encrypting a bonded phone (firmware 0.4.3) ----
//
// A bonded central encrypts the link itself when it reconnects (the HID service needs encryption). Earlier firmware
// also sent a Security Request at once. That made the dongle's security manager wait for encryption, so a link that
// dropped in that moment (a phone at the edge of range; an iPhone ended such links within 0.2 s) ended as an auth
// failure, SMP_CONN_TOUT (reported as 0x66 = 0x4D + 0x19). ESP-IDF's Bluedroid deletes the bond keys from NVS on
// every BLE auth failure (btc_dm_ble_auth_cmpl_evt, "remove bond in flash"), so after one such drop the phone could
// never reconnect: the dongle no longer had the key, the iPhone was told the key was missing and dropped the pairing.
// Now the dongle waits; only if a bonded phone has not encrypted within SEC_REQ_DELAY_MS is it asked.
#define SEC_REQ_DELAY_MS 5000

static esp_bd_addr_t s_peer;            // the connected phone
static volatile bool s_peer_bonded;     // it was bonded when it connected
static esp_timer_handle_t s_sec_timer;

static void sec_timer_cb(void *arg)
{
    if (s_link_up && !s_encrypted && s_peer_bonded) {
        link_event("sec request (the phone did not encrypt within %d ms)", SEC_REQ_DELAY_MS);
        esp_ble_set_encryption(s_peer, ESP_BLE_SEC_ENCRYPT_NO_MITM);
    }
}

static void set_state(tw_ble_state_t s);

// "connected" means the phone can receive input: an encrypted link (HID reports need encryption). A phone that is
// merely connected (unknown, or rejected pairing) is not reported as connected.
static void update_connected(void)
{
    if (s_link_up && s_encrypted) {
        set_state(TW_BLE_CONNECTED);
    }
}

static void set_state(tw_ble_state_t s)
{
    if (s_state == s) {
        return;
    }
    s_state = s;
    ESP_LOGI(TAG, "ble=%s", ble_state_name(s));
    link_on_ble_state(s);
}

static void adv_start(void)
{
    esp_err_t err = esp_ble_gap_start_advertising(&s_adv_params);
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "start_advertising failed: %d", err);
    }
}

tw_ble_state_t ble_state(void)
{
    return s_state;
}

const char *ble_state_name(tw_ble_state_t s)
{
    switch (s) {
    case TW_BLE_ADVERTISING: return "advertising";
    case TW_BLE_CONNECTED: return "connected";
    default: return "off";
    }
}

int ble_bond_count(void)
{
    int n = esp_ble_get_bond_device_num();
    return n < 0 ? 0 : n;  // -1 while the stack is still starting (seen right after boot)
}

void ble_forget_bonds(void)
{
    int n = esp_ble_get_bond_device_num();
    if (n <= 0) {
        return;
    }
    esp_ble_bond_dev_t *list = calloc(n, sizeof(esp_ble_bond_dev_t));
    if (!list) {
        return;
    }
    if (esp_ble_get_bond_device_list(&n, list) == ESP_OK) {
        for (int i = 0; i < n; i++) {
            esp_ble_remove_bond_device(list[i].bd_addr);
        }
    }
    free(list);
}

bool ble_send_keyboard(const uint8_t report[TW_KB_REPORT_LEN])
{
    if (s_state != TW_BLE_CONNECTED) {
        return false;
    }
    return esp_hidd_dev_input_set(s_hid_dev, 0, REPORT_ID_KEYBOARD, (uint8_t *)report, TW_KB_REPORT_LEN) == ESP_OK;
}

// Media keys (firmware 0.5.0+): one usage, 0 = released. Sent like keyboard reports.
bool ble_send_consumer(uint16_t usage)
{
    if (s_state != TW_BLE_CONNECTED) {
        return false;
    }
    uint8_t report[TW_CONSUMER_REPORT_LEN] = {(uint8_t)(usage & 0xFF), (uint8_t)(usage >> 8)};
    return esp_hidd_dev_input_set(s_hid_dev, 0, REPORT_ID_CONSUMER, report, TW_CONSUMER_REPORT_LEN) == ESP_OK;
}

// Mouse reports bypass esp_hidd_dev_input_set after the first one. That call waits for each notification's
// confirmation before returning, which lets only one report out every second connection event (measured 66/s at
// 7.5 ms). Keeping up to MOUSE_IN_FLIGHT notifications queued fills every connection event (up to 133/s).
// The report's attribute handle is learned from the confirmation of the first report sent through esp_hid.
#define MOUSE_IN_FLIGHT 3
static SemaphoreHandle_t s_mouse_slots;          // counting: free in-flight slots
static volatile esp_gatt_if_t s_hid_if = ESP_GATT_IF_NONE;
static volatile uint16_t s_conn_id;
static volatile uint16_t s_mouse_handle;         // 0 until learned
static volatile bool s_learning_mouse;

static void mouse_slots_reset(void)
{
    while (xSemaphoreTake(s_mouse_slots, 0) == pdTRUE) {
    }
    for (int i = 0; i < MOUSE_IN_FLIGHT; i++) {
        xSemaphoreGive(s_mouse_slots);
    }
}

bool ble_send_mouse(const uint8_t report[TW_MOUSE_REPORT_LEN])
{
    if (s_state != TW_BLE_CONNECTED) {
        return false;
    }
    if (s_mouse_handle == 0) {
        s_learning_mouse = true;
        bool ok = esp_hidd_dev_input_set(s_hid_dev, 0, REPORT_ID_MOUSE, (uint8_t *)report, TW_MOUSE_REPORT_LEN) == ESP_OK;
        s_learning_mouse = false;
        return ok;
    }
    if (xSemaphoreTake(s_mouse_slots, pdMS_TO_TICKS(200)) != pdTRUE) {
        return false;  // link stalled; the caller drops this report
    }
    for (int tries = 0; tries < 20 && s_state == TW_BLE_CONNECTED; tries++) {
        if (esp_ble_gatts_send_indicate(s_hid_if, s_conn_id, s_mouse_handle, TW_MOUSE_REPORT_LEN, (uint8_t *)report,
                                        false) == ESP_OK) {
            return true;
        }
        vTaskDelay(pdMS_TO_TICKS(2));  // congested: wait for buffers
    }
    xSemaphoreGive(s_mouse_slots);
    return false;
}

static void gap_cb(esp_gap_ble_cb_event_t event, esp_ble_gap_cb_param_t *param)
{
    switch (event) {
    case ESP_GAP_BLE_ADV_DATA_RAW_SET_COMPLETE_EVT:
    case ESP_GAP_BLE_SCAN_RSP_DATA_RAW_SET_COMPLETE_EVT:
        break;
    case ESP_GAP_BLE_ADV_START_COMPLETE_EVT:
        if (param->adv_start_cmpl.status == ESP_BT_STATUS_SUCCESS) {
            if (s_state != TW_BLE_CONNECTED) {
                set_state(TW_BLE_ADVERTISING);
            }
        } else {
            ESP_LOGE(TAG, "advertising start failed: %d", param->adv_start_cmpl.status);
        }
        break;
    case ESP_GAP_BLE_SEC_REQ_EVT:
        // The phone sent a Pairing Request: a new pairing. Only while the window is open.
        if (s_pairing_open) {
            s_pairing_attempt = true;
            esp_ble_gap_security_rsp(param->ble_security.ble_req.bd_addr, true);
        } else {
            esp_ble_gap_security_rsp(param->ble_security.ble_req.bd_addr, false);
            link_event("pairing=rejected");
        }
        break;
    case ESP_GAP_BLE_PASSKEY_NOTIF_EVT:
        // Every new pairing reaches this point (only passkey entry is accepted), whichever side started it, so this is
        // where a pairing outside the window is stopped. Seen in a real test: a phone still holding keys the dongle had
        // forgotten reconnected and a pairing began without SEC_REQ.
        if (!s_pairing_open) {
            link_event("pairing=rejected");
            esp_ble_gap_disconnect(param->ble_security.key_notif.bd_addr);
            break;
        }
        // Display-only: the dongle makes a random 6-digit passkey; the PC shows it and the user types it on the phone.
        s_pairing_attempt = true;
        link_event("pairing=passkey passkey=%06lu", (unsigned long)param->ble_security.key_notif.passkey);
        break;
    case ESP_GAP_BLE_NC_REQ_EVT:
        // Numeric comparison (DisplayYesNo): both sides show the same number; the PC user answers with "N yes|no".
        if (!s_pairing_open) {
            esp_ble_confirm_reply(param->ble_security.key_notif.bd_addr, false);
            link_event("pairing=rejected");
            esp_ble_gap_disconnect(param->ble_security.key_notif.bd_addr);
            break;
        }
        s_pairing_attempt = true;
        memcpy(s_answer_bda, param->ble_security.key_notif.bd_addr, sizeof(esp_bd_addr_t));
        s_awaiting_compare = true;
        link_event("pairing=compare passkey=%06lu", (unsigned long)param->ble_security.key_notif.passkey);
        break;
    case ESP_GAP_BLE_PASSKEY_REQ_EVT:
        // Keyboard entry (KeyboardOnly): the phone shows a passkey; the PC user types it and sends "N <digits>".
        if (!s_pairing_open) {
            esp_ble_passkey_reply(param->ble_security.ble_req.bd_addr, false, 0);
            link_event("pairing=rejected");
            esp_ble_gap_disconnect(param->ble_security.ble_req.bd_addr);
            break;
        }
        s_pairing_attempt = true;
        memcpy(s_answer_bda, param->ble_security.ble_req.bd_addr, sizeof(esp_bd_addr_t));
        s_awaiting_passkey = true;
        link_event("pairing=enter");
        break;
    case ESP_GAP_BLE_AUTH_CMPL_EVT:
        if (param->ble_security.auth_cmpl.success) {
            g_last_auth_status = 0;
            link_event("auth=ok");
            s_encrypted = true;
            update_connected();
            companion_on_encrypted(param->ble_security.auth_cmpl.bd_addr);
            if (s_pairing_open && s_pairing_attempt) {
                link_event("pairing=paired");
                led_flash_result(true);
                ble_pairing_close();
            }
            // Some phones ignore a parameter request sent before the link is encrypted; ask again now.
            request_fast_interval(param->ble_security.auth_cmpl.bd_addr);
        } else {
            g_last_auth_status = param->ble_security.auth_cmpl.fail_reason;
            int irks;
            bool still = bond_lookup(param->ble_security.auth_cmpl.bd_addr, &irks);
            link_event("auth=fail reason=0x%x addr=%s bonded_at_connect=%d bonds=%d ids=%d", param->ble_security.auth_cmpl.fail_reason,
                       addr_kind(param->ble_security.auth_cmpl.bd_addr, param->ble_security.auth_cmpl.addr_type), s_peer_bonded,
                       ble_bond_count(), irks);
            if (s_peer_bonded && !still) {
                // Bluedroid removed this phone's bond because of the failure (see SEC_REQ_DELAY_MS above).
                link_event("bond=removed-by-stack reason=0x%x", param->ble_security.auth_cmpl.fail_reason);
            }
            if (s_pairing_open && s_pairing_attempt) {
                link_event("pairing=failed reason=0x%x", param->ble_security.auth_cmpl.fail_reason);
                led_flash_result(false);
                ble_pairing_close();
            }
            if (!s_pairing_open) {
                // An unknown phone cannot pair while the window is closed: do not keep its link.
                esp_ble_gap_disconnect(param->ble_security.auth_cmpl.bd_addr);
            }
        }
        break;
    case ESP_GAP_BLE_UPDATE_CONN_PARAMS_EVT:
        if (param->update_conn_params.status == ESP_BT_STATUS_SUCCESS) {
            g_conn_interval = param->update_conn_params.conn_int;
        }
        link_event("conn status=%d interval=%d latency=%d", param->update_conn_params.status,
                   param->update_conn_params.conn_int, param->update_conn_params.latency);
        break;
    case ESP_GAP_BLE_KEY_EVT:
        // Keys exchanged while pairing; 0x2 (PID) is the phone's identity key (IRK + identity address).
        link_event("key type=0x%x", param->ble_security.ble_key.key_type);
        break;
    case ESP_GAP_BLE_REMOVE_BOND_DEV_COMPLETE_EVT:
        ESP_LOGI(TAG, "bond removed");
        break;
    default:
        break;
    }
}

// Wrap esp_hid's GATT server handler to request encryption and a short connection interval.
static void gatts_cb(esp_gatts_cb_event_t event, esp_gatt_if_t gatts_if, esp_ble_gatts_cb_param_t *param)
{
    if (companion_gatts_event(event, gatts_if, param)) {
        return;  // the companion service's own events never reach esp_hid
    }
    if (event == ESP_GATTS_CONF_EVT) {
        // Before esp_hid's handler, which releases the sender waiting in esp_hidd_dev_input_set.
        if (s_learning_mouse && s_mouse_handle == 0 && param->conf.status == ESP_GATT_OK) {
            s_hid_if = gatts_if;
            s_mouse_handle = param->conf.handle;
            link_event("mouse report handle=%u", param->conf.handle);
        } else if (s_mouse_handle != 0 && param->conf.handle == s_mouse_handle) {
            xSemaphoreGive(s_mouse_slots);
        }
    }
    esp_hidd_gatts_event_handler(event, gatts_if, param);
    if (event == ESP_GATTS_CONNECT_EVT) {
        s_conn_id = param->connect.conn_id;
        mouse_slots_reset();
        g_conn_interval = param->connect.conn_params.interval;
        // Asking for encryption makes an unbonded phone pair without the SEC_REQ check (Bluedroid treats a pairing we
        // asked for as accepted), so only bonded phones are asked.
        // A new phone starts pairing itself (it needs encryption for the HID service); asking for it here would send a
        // Security Request without MITM, and Android then failed the passkey pairing at once (confirm value error).
        // A bonded phone is asked only if it has not encrypted by itself after a while (see SEC_REQ_DELAY_MS).
        memcpy(s_peer, param->connect.remote_bda, sizeof(esp_bd_addr_t));
        int irks;
        s_peer_bonded = bond_lookup(param->connect.remote_bda, &irks);
        link_event("connect addr=%s bonded=%d bonds=%d ids=%d", addr_kind(param->connect.remote_bda, param->connect.ble_addr_type),
                   s_peer_bonded, ble_bond_count(), irks);
        esp_timer_stop(s_sec_timer);
        if (s_peer_bonded) {
            esp_timer_start_once(s_sec_timer, (uint64_t)SEC_REQ_DELAY_MS * 1000);
        }
        request_fast_interval(param->connect.remote_bda);
    }
}

static void hidd_cb(void *handler_args, esp_event_base_t base, int32_t id, void *event_data)
{
    esp_hidd_event_data_t *param = (esp_hidd_event_data_t *)event_data;
    switch ((esp_hidd_event_t)id) {
    case ESP_HIDD_START_EVENT:
        companion_register();  // after esp_hid has created its services
        adv_start();
        break;
    case ESP_HIDD_CONNECT_EVENT:
        s_link_up = true;
        update_connected();
        break;
    case ESP_HIDD_DISCONNECT_EVENT:
        ESP_LOGI(TAG, "disconnect: %s",
                 esp_hid_disconnect_reason_str(esp_hidd_dev_transport_get(param->disconnect.dev), param->disconnect.reason));
        s_link_up = false;
        s_encrypted = false;
        esp_timer_stop(s_sec_timer);
        companion_reset();
        g_last_disconnect_reason = param->disconnect.reason;
        g_conn_interval = 0;
        mouse_slots_reset();
        link_event("disconnect reason=0x%x", param->disconnect.reason);
        set_state(TW_BLE_OFF);
        adv_start();
        break;
    case ESP_HIDD_OUTPUT_EVENT:
        // Keyboard LEDs from the phone; not used yet.
        break;
    default:
        break;
    }
}

static void ble_init(void)
{
    ESP_ERROR_CHECK(esp_bt_controller_mem_release(ESP_BT_MODE_CLASSIC_BT));
    esp_bt_controller_config_t bt_cfg = BT_CONTROLLER_INIT_CONFIG_DEFAULT();
    ESP_ERROR_CHECK(esp_bt_controller_init(&bt_cfg));
    ESP_ERROR_CHECK(esp_bt_controller_enable(ESP_BT_MODE_BLE));
    ESP_ERROR_CHECK(esp_bluedroid_init());
    ESP_ERROR_CHECK(esp_bluedroid_enable());
    ESP_ERROR_CHECK(esp_ble_gap_register_callback(gap_cb));

    // LE Secure Connections + bonding + MITM, keyboard entry: the dongle declares KeyboardOnly like a Bluetooth
    // keyboard, the phone shows a 6-digit passkey and the user types it on the PC ("N <digits>"). The display-only
    // variant (the PC shows the dongle's passkey, "I 0") failed on a Galaxy Z Fold7 with Android 16 within the same
    // second the passkey was made (confirm value error, the phone's dialog closed at once), with SC and legacy alike.
    // Weaker methods (Just Works) are refused. Phones bonded by older firmware keep reconnecting: the HID service
    // needs encryption, not MITM.
    esp_ble_auth_req_t auth_req = ESP_LE_AUTH_REQ_SC_MITM_BOND;
    esp_ble_io_cap_t iocap = s_io_cap;
    uint8_t only_specified = ESP_BLE_ONLY_ACCEPT_SPECIFIED_AUTH_ENABLE;
    uint8_t key_size = 16;
    uint8_t init_key = ESP_BLE_ENC_KEY_MASK | ESP_BLE_ID_KEY_MASK;
    uint8_t rsp_key = ESP_BLE_ENC_KEY_MASK | ESP_BLE_ID_KEY_MASK;
    esp_ble_gap_set_security_param(ESP_BLE_SM_AUTHEN_REQ_MODE, &auth_req, 1);
    esp_ble_gap_set_security_param(ESP_BLE_SM_IOCAP_MODE, &iocap, 1);
    esp_ble_gap_set_security_param(ESP_BLE_SM_ONLY_ACCEPT_SPECIFIED_SEC_AUTH, &only_specified, 1);
    esp_ble_gap_set_security_param(ESP_BLE_SM_MAX_KEY_SIZE, &key_size, 1);
    esp_ble_gap_set_security_param(ESP_BLE_SM_SET_INIT_KEY, &init_key, 1);
    esp_ble_gap_set_security_param(ESP_BLE_SM_SET_RSP_KEY, &rsp_key, 1);

    // "Twinput-" + the stored suffix or the address's last 4 hex digits (decided by the user 2026-12-07).
    load_name();
    s_hid_config.device_name = s_name;
    ESP_ERROR_CHECK(esp_ble_gap_set_device_name(s_name));

    const esp_timer_create_args_t timer_args = {.callback = pairing_timer_cb, .name = "pairing"};
    ESP_ERROR_CHECK(esp_timer_create(&timer_args, &s_pairing_timer));
    const esp_timer_create_args_t sec_args = {.callback = sec_timer_cb, .name = "secreq"};
    ESP_ERROR_CHECK(esp_timer_create(&sec_args, &s_sec_timer));
    config_adv(false);  // pairing starts closed
    config_scan_rsp();

    s_mouse_slots = xSemaphoreCreateCounting(MOUSE_IN_FLIGHT, MOUSE_IN_FLIGHT);
    ESP_ERROR_CHECK(esp_ble_gatts_register_callback(gatts_cb));
    ESP_ERROR_CHECK(esp_hidd_dev_init(&s_hid_config, ESP_HID_TRANSPORT_BLE, hidd_cb, &s_hid_dev));
    esp_hidd_dev_battery_set(s_hid_dev, 100);
}

void app_main(void)
{
    esp_err_t err = nvs_flash_init();
    if (err == ESP_ERR_NVS_NO_FREE_PAGES || err == ESP_ERR_NVS_NEW_VERSION_FOUND) {
        ESP_ERROR_CHECK(nvs_flash_erase());
        err = nvs_flash_init();
    }
    ESP_ERROR_CHECK(err);

    link_start();
    led_start();
    ble_init();
}
