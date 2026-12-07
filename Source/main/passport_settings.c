#include "passport.h"
#include "bsp_display.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "freertos/semphr.h"
#include "nvs.h"
#include "esp_log.h"
#include "esp_system.h"
#include <stdatomic.h>
#include <stdlib.h>

static atomic_uint levels;
static atomic_uint speech_rate = 100;
static atomic_bool narration_enabled = true;
static TaskHandle_t saver;
static SemaphoreHandle_t storage;
static atomic_bool reset_requested;
enum { DEFAULT_BRIGHTNESS = 100, FIRST_BOOT_VOLUME = 30, RESET_VOLUME = 90 };
uint8_t dot_brightness(void) { return atomic_load(&levels) >> 8; }
uint8_t dot_volume(void) { return (uint8_t)atomic_load(&levels); }
uint16_t dot_speech_rate(void) { return atomic_load(&speech_rate); }
bool dot_narration_enabled(void) { return atomic_load(&narration_enabled); }

bool dot_store_pair(const dot_pair_t *pair)
{
    xSemaphoreTake(storage,portMAX_DELAY);
    nvs_handle_t handle;
    bool ok=false;
    if (!atomic_load(&reset_requested) && nvs_open("codex_dot",NVS_READWRITE,&handle)==ESP_OK) {
        ok=nvs_set_blob(handle,"pair_v1",pair,sizeof(*pair))==ESP_OK && nvs_commit(handle)==ESP_OK;
        nvs_close(handle);
    }
    xSemaphoreGive(storage);
    return ok;
}

void dot_request_reset(void)
{
    atomic_store(&reset_requested,true);
    xTaskNotifyGive(saver);
}

static void save_changes(void *unused)
{
    for (;;) {
        ulTaskNotifyTake(pdTRUE,portMAX_DELAY);
        while (!atomic_load(&reset_requested) && ulTaskNotifyTake(pdTRUE,pdMS_TO_TICKS(350))) { }
        xSemaphoreTake(storage,portMAX_DELAY);
        bool reset=atomic_load(&reset_requested);
        nvs_handle_t handle;
        esp_err_t err=nvs_open("codex_dot",NVS_READWRITE,&handle);
        if (err==ESP_OK) {
            if (reset) {
                err=nvs_erase_all(handle);
                if (err==ESP_OK) err=nvs_set_u16(handle,"levels",(DEFAULT_BRIGHTNESS<<8)|RESET_VOLUME);
            } else {
                err=nvs_set_u16(handle,"levels",(uint16_t)atomic_load(&levels));
                if (err==ESP_OK) err=nvs_set_u16(handle,"rate_pct",dot_speech_rate());
                if (err==ESP_OK) err=nvs_set_u8(handle,"narrate",dot_narration_enabled());
            }
            if (err==ESP_OK) err=nvs_commit(handle);
            nvs_close(handle);
        }
        if (reset && err==ESP_OK) esp_restart();
        xSemaphoreGive(storage);
        if (err!=ESP_OK) {
            ESP_LOGW("settings","NVS update failed: %s",esp_err_to_name(err));
            if (reset) {
                atomic_store(&reset_requested,false);
                dot_reset_failed();
            }
        }
    }
}

void dot_settings_init(void)
{
    uint16_t stored=(DEFAULT_BRIGHTNESS<<8)|FIRST_BOOT_VOLUME;
    bool narrate=true;
    storage=xSemaphoreCreateMutex();
    configASSERT(storage);
    nvs_handle_t handle;
    if (nvs_open("codex_dot",NVS_READONLY,&handle)==ESP_OK) {
        uint16_t value;
        if (nvs_get_u16(handle,"levels",&value)==ESP_OK && (value>>8)>=10 &&
            (value>>8)<=100 && (value&255)<=100) stored=value;
        uint16_t rate=100;
        if (nvs_get_u16(handle,"rate_pct",&rate)==ESP_ERR_NVS_NOT_FOUND) {
            uint8_t previous=100;
            if (nvs_get_u8(handle,"speech_rate",&previous)==ESP_OK) rate=previous;
        }
        atomic_store(&speech_rate,dot_valid_speech_rate(rate));
        uint8_t saved_narration;
        if (nvs_get_u8(handle,"narrate",&saved_narration)==ESP_OK) narrate=saved_narration!=0;
        nvs_close(handle);
    }
    atomic_store(&levels,stored);
    atomic_store(&narration_enabled,narrate);
    if (xTaskCreate(save_changes,"dot_settings",3072,NULL,2,&saver)!=pdPASS) abort();
}

void dot_adjust(dot_setting_t setting,int step)
{
    if (setting==DOT_NARRATION) {
        bool enabled=step>0;
        if (step!=0 && atomic_exchange(&narration_enabled,enabled)!=enabled) xTaskNotifyGive(saver);
        return;
    }
    if (setting==DOT_SPEECH_RATE) {
        uint16_t next=dot_step_speech_rate(dot_speech_rate(),step);
        if (atomic_exchange(&speech_rate,next)!=next) xTaskNotifyGive(saver);
        return;
    }
    bool light=setting==DOT_BRIGHTNESS;
    int brightness=dot_brightness(),volume=dot_volume();
    int *value=light ? &brightness : &volume;
    *value=dot_step_level(*value,step,light);
    unsigned next=((unsigned)brightness<<8)|(unsigned)volume;
    if (atomic_exchange(&levels,next)==next) return;
    if (light) bsp_display_backlight(brightness);
    xTaskNotifyGive(saver);
}
