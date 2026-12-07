#include <assert.h>
#include <setjmp.h>
#include <stdio.h>
#include <string.h>
#include "demo_test_stubs.h"

#define configASSERT assert
SemaphoreHandle_t xSemaphoreCreateMutex(void);
void xTaskNotifyGive(TaskHandle_t task);
uint32_t ulTaskNotifyTake(int clear, TickType_t timeout);
#include "../main/passport_settings.c"

static struct { bool paired, has_narration; uint16_t rate, levels; uint8_t legacy, narration; } flash, pending;
static bool locked, failed, reported;
static int notices;
static jmp_buf worker_exit;
static struct test_sem { int unused; } mutex;
static struct test_task { int unused; } task;

SemaphoreHandle_t xSemaphoreCreateMutex(void) {return &mutex;}
int xSemaphoreTake(SemaphoreHandle_t s,TickType_t t) {assert(s==&mutex && !locked);locked=true;return 1;}
int xSemaphoreGive(SemaphoreHandle_t s) {assert(s==&mutex && locked);locked=false;return 1;}
int xTaskCreate(TaskFunction_t f,const char *n,unsigned stack,void *a,unsigned p,TaskHandle_t *out) {*out=&task;return pdPASS;}
void xTaskNotifyGive(TaskHandle_t t) {assert(t==&task);notices++;}
uint32_t ulTaskNotifyTake(int clear,TickType_t timeout) {
    if (notices) {notices=0;return 1;}
    if (timeout==portMAX_DELAY) longjmp(worker_exit,1);
    return 0;
}
void esp_restart(void) {longjmp(worker_exit,2);}
void dot_reset_failed(void) {reported=true;}
void test_log(const char *tag,const char *fmt,...) {}
const char *esp_err_to_name(esp_err_t e) {return "test";}
void bsp_display_backlight(uint8_t percent) {}
esp_err_t nvs_open(const char *name,int mode,nvs_handle_t *h) {
    assert(!strcmp(name,"codex_dot"));pending=flash;*h=1;return ESP_OK;
}
void nvs_close(nvs_handle_t h) {}
esp_err_t nvs_get_u8(nvs_handle_t h,const char *key,uint8_t *v) {
    if (!strcmp(key,"narrate")) {
        if (!flash.has_narration) return ESP_ERR_NVS_NOT_FOUND;
        *v=flash.narration; return ESP_OK;
    }
    assert(!strcmp(key,"speech_rate"));*v=flash.legacy;return *v?ESP_OK:ESP_ERR_NVS_NOT_FOUND;
}
esp_err_t nvs_set_u8(nvs_handle_t h,const char *key,uint8_t v) {
    assert(!strcmp(key,"narrate") && v<=1);pending.has_narration=true;pending.narration=v;return ESP_OK;
}
esp_err_t nvs_get_u16(nvs_handle_t h,const char *key,uint16_t *v) {
    *v=!strcmp(key,"levels")?flash.levels:flash.rate;return *v?ESP_OK:ESP_ERR_NVS_NOT_FOUND;
}
esp_err_t nvs_set_u16(nvs_handle_t h,const char *key,uint16_t v) {
    if (!strcmp(key,"levels")) pending.levels=v; else {assert(!strcmp(key,"rate_pct"));pending.rate=v;}
    return ESP_OK;
}
esp_err_t nvs_set_blob(nvs_handle_t h,const char *key,const void *p,size_t n) {
    assert(!strcmp(key,"pair_v1") && n==sizeof(dot_pair_t));pending.paired=true;return ESP_OK;
}
esp_err_t nvs_erase_all(nvs_handle_t h) {memset(&pending,0,sizeof(pending));return ESP_OK;}
esp_err_t nvs_commit(nvs_handle_t h) {if(failed) return ESP_FAIL;flash=pending;return ESP_OK;}
static int run_worker(void) {int event=setjmp(worker_exit);if(!event) save_changes(NULL);return event;}

int main(void) {
    dot_pair_t pair={0};
    dot_settings_init();assert(dot_brightness()==100 && dot_volume()==30 && dot_narration_enabled());
    flash.legacy=200;flash.levels=(80u<<8)|40;flash.paired=true;
    dot_settings_init();
    assert(dot_speech_rate()==200 && dot_brightness()==80 && dot_volume()==40 && dot_narration_enabled());
    dot_adjust(DOT_NARRATION,-1);assert(!dot_narration_enabled());
    dot_adjust(DOT_SPEECH_RATE,1);dot_adjust(DOT_SPEECH_RATE,1);
    assert(run_worker()==1 && flash.rate==300);
    dot_settings_init();assert(dot_speech_rate()==300 && !dot_narration_enabled());
    failed=true;dot_request_reset();
    assert(!dot_store_pair(&pair));
    assert(run_worker()==1 && reported && flash.paired && flash.rate==300);
    failed=false;dot_request_reset();
    assert(run_worker()==2 && !flash.paired && flash.rate==0 && flash.levels==((100u<<8)|90u) && flash.legacy==0);
    locked=false;atomic_store(&reset_requested,false);
    dot_settings_init();assert(dot_speech_rate()==100 && dot_brightness()==100 && dot_volume()==90 && dot_narration_enabled());
    assert(dot_store_pair(&pair) && flash.paired);
    dot_settings_init();assert(dot_volume()==90);
    dot_adjust(DOT_VOLUME,-1);assert(run_worker()==1);
    dot_settings_init();assert(dot_volume()==80);
    dot_adjust(DOT_NARRATION,-1);assert(run_worker()==1);
    dot_adjust(DOT_NARRATION,1);assert(run_worker()==1);
    dot_settings_init();assert(dot_narration_enabled() && dot_volume()==80);
    puts("Passport reset, migration, failed commit and USB re-pair: PASS");
    return 0;
}
