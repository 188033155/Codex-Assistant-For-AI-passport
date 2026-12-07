#include <assert.h>
#include <stdio.h>
#include "bsp_display.h"
#include "nvs_flash.h"
#include "passport.h"

void app_main(void);
struct _lv_display_t { int unused; };
static struct _lv_display_t display;
static bool paired, screen_created, pairing_page, network_started;
static uint8_t brightness;

esp_err_t nvs_flash_init(void) { return ESP_OK; }
esp_err_t bsp_display_init(void) { brightness = 0; return ESP_OK; }
struct _lv_display_t *bsp_lvgl_init(void) { return &display; }
void dot_settings_init(void) {}
uint8_t dot_brightness(void) { return 70; }
void dot_screen_start(void) { screen_created = true; }
void bsp_display_backlight(uint8_t percent)
{
    assert(screen_created && percent <= 100);
    brightness = percent;
}
void dot_usb_start(void) { assert(brightness > 0); }
bool dot_load(dot_pair_t *pair) { (void)pair; return paired; }
void dot_net_start(const dot_pair_t *pair) { assert(pair); network_started = true; }
void dot_screen(const dot_card_t *card, const char *connection)
{
    assert(!card && connection && *connection);
    pairing_page = true;
}

static void check_startup(bool has_pairing)
{
    paired = has_pairing;
    screen_created = pairing_page = network_started = false;
    app_main();
    assert(brightness == 70);
    assert(pairing_page == !paired && network_started == paired);
}

int main(void)
{
    check_startup(false);
    check_startup(true);
    puts("Passport startup backlight: PASS (unpaired and paired)");
    return 0;
}
