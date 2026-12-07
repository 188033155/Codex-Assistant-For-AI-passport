#include "passport.h"
#include "bsp_display.h"
#include "nvs_flash.h"
#include "esp_check.h"
#include <stdlib.h>

void app_main(void)
{
    ESP_ERROR_CHECK(nvs_flash_init());
    ESP_ERROR_CHECK(bsp_display_init());
    if (!bsp_lvgl_init()) abort();
    dot_settings_init();
    dot_screen_start();
    bsp_display_backlight(dot_brightness());
    dot_usb_start();
    static dot_pair_t pair;
    if (dot_load(&pair)) dot_net_start(&pair);
    else dot_screen(NULL, "请通过 USB 配对");
}
