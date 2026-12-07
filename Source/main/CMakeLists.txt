idf_component_register(
    SRCS "passport.c" "passport_model.c" "passport_screen.c" "passport_net.c"
         "passport_usb.c" "passport_settings.c" "fonts/passport_font.c"
    INCLUDE_DIRS "."
    REQUIRES bsp esp_event esp_netif esp_wifi nvs_flash esp-tls json esp_driver_usb_serial_jtag
)
target_compile_definitions(${COMPONENT_LIB} PRIVATE LV_LVGL_H_INCLUDE_SIMPLE)
