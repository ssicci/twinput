# Board support: the ESP32-S3-Zero shows its state on a WS2812 LED; ESP32-C3 boards on a 0.42" OLED, or without
# one on a WS2812 (GPIO10) or plain (GPIO8) LED.
if(IDF_TARGET STREQUAL "esp32c3")  # not CONFIG_*: requirements are expanded before Kconfig values exist
    set(status_srcs "oled.c" "led.c")
    set(status_requires esp_driver_i2c esp_driver_ledc)
else()
    set(status_srcs "led.c")
    set(status_requires "")
endif()

idf_component_register(SRCS "main.c" "link.c" "companion.c" ${status_srcs}
                       INCLUDE_DIRS "."
                       REQUIRES bt esp_hid nvs_flash esp_driver_usb_serial_jtag esp_timer ${status_requires})
