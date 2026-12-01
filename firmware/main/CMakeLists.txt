idf_component_register(SRCS "main.c" "link.c" "led.c" "companion.c"
                       INCLUDE_DIRS "."
                       REQUIRES bt esp_hid nvs_flash esp_driver_usb_serial_jtag esp_timer)
