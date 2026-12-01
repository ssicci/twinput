// Companion service: a custom GATT service through which the phone app (Android now, iOS later) reports the
// phone's screen size, rotation, fold state and model. The dongle forwards each report to the PC
// ("EVENT screen ...", "EVENT model ...") and keeps the last one for STATUS.
//
// Only an encrypted (bonded) phone can write. Its events are handled here and never passed to esp_hid, which
// would free its own database buffer on any CREAT_ATTR_TAB event. The service is registered after esp_hid has
// finished creating its services (ESP_HIDD_START_EVENT) for the same reason.

#include <stdio.h>
#include <string.h>

#include "esp_gatts_api.h"
#include "esp_log.h"
#include "nvs.h"

#include "twinput.h"

static const char *TAG = "companion";

#define APP_ID 0x7A01
#define MODEL_MAX 20      // fits one write with the default ATT MTU (23)
#define SCREEN_LEN_MIN 7  // version 1 layout without the reserved byte

// 128-bit UUIDs, little-endian as Bluedroid wants them.
// Service 6d3f0001-2a4b-4c8e-9a1f-7e5b3c9d2f10, characteristics ...0002 (screen), ...0003 (model), ...0004 (info).
#define TW_UUID(n) {0x10, 0x2f, 0x9d, 0x3c, 0x5b, 0x7e, 0x1f, 0x9a, 0x8e, 0x4c, 0x4b, 0x2a, (n), 0x00, 0x3f, 0x6d}
static const uint8_t SERVICE_UUID[16] = TW_UUID(0x01);
static const uint8_t SCREEN_UUID[16] = TW_UUID(0x02);
static const uint8_t MODEL_UUID[16] = TW_UUID(0x03);
static const uint8_t INFO_UUID[16] = TW_UUID(0x04);

static const uint16_t PRIMARY_SERVICE = ESP_GATT_UUID_PRI_SERVICE;
static const uint16_t CHAR_DECLARATION = ESP_GATT_UUID_CHAR_DECLARE;
static const uint8_t PROP_WRITE = ESP_GATT_CHAR_PROP_BIT_WRITE | ESP_GATT_CHAR_PROP_BIT_WRITE_NR;
static const uint8_t PROP_READ = ESP_GATT_CHAR_PROP_BIT_READ;

enum { IDX_SVC, IDX_SCREEN_DECL, IDX_SCREEN, IDX_MODEL_DECL, IDX_MODEL, IDX_INFO_DECL, IDX_INFO, IDX_COUNT };

static uint8_t s_screen_buf[8];
static uint8_t s_model_buf[MODEL_MAX];
static char s_info[32];

static esp_gatts_attr_db_t s_db[IDX_COUNT] = {
    [IDX_SVC] = {{ESP_GATT_AUTO_RSP}, {ESP_UUID_LEN_16, (uint8_t *)&PRIMARY_SERVICE, ESP_GATT_PERM_READ,
                                       sizeof(SERVICE_UUID), sizeof(SERVICE_UUID), (uint8_t *)SERVICE_UUID}},
    [IDX_SCREEN_DECL] = {{ESP_GATT_AUTO_RSP}, {ESP_UUID_LEN_16, (uint8_t *)&CHAR_DECLARATION, ESP_GATT_PERM_READ,
                                               1, 1, (uint8_t *)&PROP_WRITE}},
    [IDX_SCREEN] = {{ESP_GATT_AUTO_RSP}, {ESP_UUID_LEN_128, (uint8_t *)SCREEN_UUID, ESP_GATT_PERM_WRITE_ENCRYPTED,
                                          sizeof(s_screen_buf), 0, s_screen_buf}},
    [IDX_MODEL_DECL] = {{ESP_GATT_AUTO_RSP}, {ESP_UUID_LEN_16, (uint8_t *)&CHAR_DECLARATION, ESP_GATT_PERM_READ,
                                              1, 1, (uint8_t *)&PROP_WRITE}},
    [IDX_MODEL] = {{ESP_GATT_AUTO_RSP}, {ESP_UUID_LEN_128, (uint8_t *)MODEL_UUID, ESP_GATT_PERM_WRITE_ENCRYPTED,
                                         sizeof(s_model_buf), 0, s_model_buf}},
    [IDX_INFO_DECL] = {{ESP_GATT_AUTO_RSP}, {ESP_UUID_LEN_16, (uint8_t *)&CHAR_DECLARATION, ESP_GATT_PERM_READ,
                                             1, 1, (uint8_t *)&PROP_READ}},
    [IDX_INFO] = {{ESP_GATT_AUTO_RSP}, {ESP_UUID_LEN_128, (uint8_t *)INFO_UUID, ESP_GATT_PERM_READ_ENCRYPTED,
                                        sizeof(s_info), 0, (uint8_t *)s_info}},
};

static esp_gatt_if_t s_if = ESP_GATT_IF_NONE;
static uint16_t s_handles[IDX_COUNT];

// Last report since the phone connected (0 = none).
static volatile uint16_t s_width, s_height;
static volatile uint8_t s_rotation, s_fold;
static char s_model[MODEL_MAX * 3 + 1];

void companion_register(void)
{
    if (s_if != ESP_GATT_IF_NONE) {
        return;
    }
    int n = snprintf(s_info, sizeof(s_info), "Twinput fw=%s companion=1", TW_FW_VERSION);
    s_db[IDX_INFO].att_desc.length = (uint16_t)n;
    esp_err_t err = esp_ble_gatts_app_register(APP_ID);
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "app_register failed: %d", err);
    }
}

// Android and iOS cache a bonded device's GATT database and re-read it only when told. After a firmware update
// that changes services (0.4.0 added this one), the phone would not see them until its cache is cleared. So once
// per firmware version, the first encrypted connection gets a Service Changed indication. The version that was
// announced is kept in NVS.
void companion_on_encrypted(const uint8_t *bda)
{
    if (s_if == ESP_GATT_IF_NONE) {
        return;
    }
    nvs_handle_t h;
    if (nvs_open("twinput", NVS_READWRITE, &h) != ESP_OK) {
        return;
    }
    char done[16] = "";
    size_t len = sizeof(done);
    if (nvs_get_str(h, "sc_fw", done, &len) != ESP_OK || strcmp(done, TW_FW_VERSION) != 0) {
        esp_bd_addr_t addr;
        memcpy(addr, bda, sizeof(addr));
        if (esp_ble_gatts_send_service_change_indication(s_if, addr) == ESP_OK) {
            nvs_set_str(h, "sc_fw", TW_FW_VERSION);
            nvs_commit(h);
            link_event("companion=service-changed");
        }
    }
    nvs_close(h);
}

void companion_reset(void)
{
    s_width = 0;
    s_height = 0;
    s_rotation = 0;
    s_fold = 0;
    s_model[0] = '\0';
}

int companion_status(char *buf, size_t size)
{
    if (s_width == 0) {
        return snprintf(buf, size, "screen=none");
    }
    return snprintf(buf, size, "screen=%ux%u rot=%u fold=%u", s_width, s_height, s_rotation, s_fold);
}

// Model names go to the PC as one token: keep printable ASCII except space and '=', which become '_'.
static void sanitize_model(const uint8_t *v, int len)
{
    int o = 0;
    for (int i = 0; i < len && i < MODEL_MAX && v[i] != 0; i++) {
        char c = (char)v[i];
        s_model[o++] = (c > ' ' && c < 0x7f && c != '=') ? c : '_';
    }
    s_model[o] = '\0';
}

static void on_write(const esp_ble_gatts_cb_param_t *param)
{
    const uint8_t *v = param->write.value;
    int len = param->write.len;
    if (param->write.handle == s_handles[IDX_SCREEN]) {
        if (len < SCREEN_LEN_MIN || v[0] != 1) {
            link_event("companion=bad-screen len=%d", len);
            return;
        }
        uint16_t w = (uint16_t)(v[1] | (v[2] << 8));
        uint16_t h = (uint16_t)(v[3] | (v[4] << 8));
        if (w == 0 || h == 0 || v[5] > 3 || v[6] > 3) {
            link_event("companion=bad-screen len=%d", len);
            return;
        }
        s_width = w;
        s_height = h;
        s_rotation = v[5];
        s_fold = v[6];
        link_event("screen w=%u h=%u rot=%u fold=%u", w, h, v[5], v[6]);
    } else if (param->write.handle == s_handles[IDX_MODEL]) {
        sanitize_model(v, len);
        link_event("model name=%s", s_model[0] ? s_model : "-");
    }
}

bool companion_gatts_event(esp_gatts_cb_event_t event, esp_gatt_if_t gatts_if, esp_ble_gatts_cb_param_t *param)
{
    if (event == ESP_GATTS_REG_EVT && param->reg.app_id == APP_ID) {
        if (param->reg.status != ESP_GATT_OK) {
            ESP_LOGE(TAG, "register failed: %d", param->reg.status);
            return true;
        }
        s_if = gatts_if;
        esp_ble_gatts_create_attr_tab(s_db, gatts_if, IDX_COUNT, 0);
        return true;
    }
    if (s_if == ESP_GATT_IF_NONE || gatts_if != s_if) {
        return false;  // not ours: esp_hid's
    }
    switch (event) {
    case ESP_GATTS_CREAT_ATTR_TAB_EVT:
        if (param->add_attr_tab.status != ESP_GATT_OK || param->add_attr_tab.num_handle != IDX_COUNT) {
            ESP_LOGE(TAG, "attribute table failed: %d", param->add_attr_tab.status);
            break;
        }
        memcpy(s_handles, param->add_attr_tab.handles, sizeof(s_handles));
        esp_ble_gatts_start_service(s_handles[IDX_SVC]);
        link_event("companion=ready");
        break;
    case ESP_GATTS_WRITE_EVT:
        if (!param->write.is_prep) {
            on_write(param);
        }
        break;
    default:
        break;
    }
    return true;
}
