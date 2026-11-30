// Twinput dongle: BLE HID (HID over GATT) keyboard + mouse driven over USB serial.
// Protocol: docs/dongle.md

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
#include "freertos/FreeRTOS.h"
#include "freertos/semphr.h"
#include "freertos/task.h"
#include "nvs_flash.h"

#include "twinput.h"

static const char *TAG = "twinput";

#define DEVICE_NAME "Twinput"
#define REPORT_ID_KEYBOARD 1
#define REPORT_ID_MOUSE 2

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
};

static esp_hid_raw_report_map_t s_report_maps[] = {
    {.data = s_report_map, .len = sizeof(s_report_map)},
};

static esp_hid_device_config_t s_hid_config = {
    .vendor_id = 0x0000,  // no USB-IF ids claimed; only shown in the Device Information service
    .product_id = 0x0000,
    .version = 0x0100,
    .device_name = DEVICE_NAME,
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
    return esp_ble_get_bond_device_num();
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
    case ESP_GAP_BLE_ADV_DATA_SET_COMPLETE_EVT:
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
        esp_ble_gap_security_rsp(param->ble_security.ble_req.bd_addr, true);
        break;
    case ESP_GAP_BLE_NC_REQ_EVT:
        esp_ble_confirm_reply(param->ble_security.key_notif.bd_addr, true);
        break;
    case ESP_GAP_BLE_AUTH_CMPL_EVT:
        if (param->ble_security.auth_cmpl.success) {
            g_last_auth_status = 0;
            link_event("auth=ok");
            // Some phones ignore a parameter request sent before the link is encrypted; ask again now.
            request_fast_interval(param->ble_security.auth_cmpl.bd_addr);
        } else {
            g_last_auth_status = param->ble_security.auth_cmpl.fail_reason;
            link_event("auth=fail reason=0x%x", param->ble_security.auth_cmpl.fail_reason);
        }
        break;
    case ESP_GAP_BLE_UPDATE_CONN_PARAMS_EVT:
        if (param->update_conn_params.status == ESP_BT_STATUS_SUCCESS) {
            g_conn_interval = param->update_conn_params.conn_int;
        }
        link_event("conn status=%d interval=%d latency=%d", param->update_conn_params.status,
                   param->update_conn_params.conn_int, param->update_conn_params.latency);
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
        esp_ble_set_encryption(param->connect.remote_bda, ESP_BLE_SEC_ENCRYPT_NO_MITM);
        request_fast_interval(param->connect.remote_bda);
    }
}

static void hidd_cb(void *handler_args, esp_event_base_t base, int32_t id, void *event_data)
{
    esp_hidd_event_data_t *param = (esp_hidd_event_data_t *)event_data;
    switch ((esp_hidd_event_t)id) {
    case ESP_HIDD_START_EVENT:
        adv_start();
        break;
    case ESP_HIDD_CONNECT_EVENT:
        set_state(TW_BLE_CONNECTED);
        break;
    case ESP_HIDD_DISCONNECT_EVENT:
        ESP_LOGI(TAG, "disconnect: %s",
                 esp_hid_disconnect_reason_str(esp_hidd_dev_transport_get(param->disconnect.dev), param->disconnect.reason));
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

    // LE Secure Connections + bonding, no input/output on the dongle (Just Works).
    esp_ble_auth_req_t auth_req = ESP_LE_AUTH_REQ_SC_BOND;
    esp_ble_io_cap_t iocap = ESP_IO_CAP_NONE;
    uint8_t key_size = 16;
    uint8_t init_key = ESP_BLE_ENC_KEY_MASK | ESP_BLE_ID_KEY_MASK;
    uint8_t rsp_key = ESP_BLE_ENC_KEY_MASK | ESP_BLE_ID_KEY_MASK;
    esp_ble_gap_set_security_param(ESP_BLE_SM_AUTHEN_REQ_MODE, &auth_req, 1);
    esp_ble_gap_set_security_param(ESP_BLE_SM_IOCAP_MODE, &iocap, 1);
    esp_ble_gap_set_security_param(ESP_BLE_SM_MAX_KEY_SIZE, &key_size, 1);
    esp_ble_gap_set_security_param(ESP_BLE_SM_SET_INIT_KEY, &init_key, 1);
    esp_ble_gap_set_security_param(ESP_BLE_SM_SET_RSP_KEY, &rsp_key, 1);

    ESP_ERROR_CHECK(esp_ble_gap_set_device_name(DEVICE_NAME));

    // HID service UUID 0x1812 in 128-bit form; Bluedroid advertises it as a 16-bit UUID.
    static uint8_t hid_uuid128[16] = {
        0xfb, 0x34, 0x9b, 0x5f, 0x80, 0x00, 0x00, 0x80, 0x00, 0x10, 0x00, 0x00, 0x12, 0x18, 0x00, 0x00,
    };
    esp_ble_adv_data_t adv = {
        .set_scan_rsp = false,
        .include_name = true,
        .include_txpower = false,
        .min_interval = 0x0006,
        .max_interval = 0x000C,
        .appearance = ESP_HID_APPEARANCE_KEYBOARD,
        .service_uuid_len = sizeof(hid_uuid128),
        .p_service_uuid = hid_uuid128,
        .flag = ESP_BLE_ADV_FLAG_GEN_DISC | ESP_BLE_ADV_FLAG_BREDR_NOT_SPT,
    };
    ESP_ERROR_CHECK(esp_ble_gap_config_adv_data(&adv));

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
    ble_init();
}
