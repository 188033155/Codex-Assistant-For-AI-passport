#include "passport.h"
#include "bsp_display.h"
#include "bsp_button.h"
#include "freertos/FreeRTOS.h"
#include "freertos/queue.h"
#include "lvgl.h"
#include <stdio.h>
#include <string.h>
#include <stdatomic.h>

LV_FONT_DECLARE(passport_font);
static lv_obj_t *badge, *source, *body, *viewport, *choice, *footer, *dot;
static lv_obj_t *menu_hint;
static QueueHandle_t keys, answers, replays, recordings;
static bool settings, recording;
static bool confirm_reset, resetting;
static dot_setting_t setting=DOT_BRIGHTNESS;
static atomic_bool ok_held;
static char voice_hint[160], setup_hint[132];
static lv_obj_t *overlay, *overlay_text;

static void show_overlay(const char *text)
{
    lv_label_set_text(overlay_text,text);
    lv_obj_remove_flag(overlay,LV_OBJ_FLAG_HIDDEN);
    lv_obj_move_foreground(overlay);
}
static dot_card_t current;
static int selected;
static char last_connection[64];
static bool reading, sending;
typedef struct { bsp_btn_t key; bsp_btn_ev_t event; } key_event_t;

static lv_obj_t *label(lv_obj_t *parent, int x, int y, int width, unsigned color)
{
    lv_obj_t *obj=lv_label_create(parent);
    lv_label_set_text(obj,"");
    lv_obj_set_pos(obj,x,y);
    lv_obj_set_width(obj,width);
    lv_obj_set_style_text_font(obj,&passport_font,0);
    lv_obj_set_style_text_color(obj,lv_color_hex(color),0);
    lv_obj_set_style_text_line_space(obj,-4,0);
    return obj;
}

static void controls(void)
{
    if (recording || resetting || confirm_reset || setup_hint[0]) {
        lv_obj_add_flag(menu_hint,LV_OBJ_FLAG_HIDDEN);
    } else {
        lv_label_set_text_static(menu_hint,settings ? "双击 OK 退出设置" : "双击 OK 进入设置");
        lv_obj_remove_flag(menu_hint,LV_OBJ_FLAG_HIDDEN);
    }
    if (resetting) { show_overlay("正在重置设备…"); return; }
    if (confirm_reset) {
        show_overlay("重置这台 Passport？\n清除配对、无线网络、设置和本机消息。\n长按 OK 确认\n短按 OK 返回");
        return;
    }
    if (settings) {
        char levels[220];
        snprintf(levels,sizeof(levels),"设备设置\n%s亮度  %u%%\n%s音量  %u%%\n%s朗读速度  %u%%\n%s朗读内容  %s\n%s重置设备\n%s",
            setting==DOT_BRIGHTNESS?"> ":"  ",dot_brightness(),
            setting==DOT_VOLUME?"> ":"  ",dot_volume(),
            setting==DOT_SPEECH_RATE?"> ":"  ",dot_speech_rate(),
            setting==DOT_NARRATION?"> ":"  ",dot_narration_enabled()?"是":"否",
            setting==DOT_RESET?"> ":"  ",setting==DOT_NARRATION?"上键是  下键否":
                setting==DOT_RESET?"上键进入  OK 切换":"上下调节  OK 切换");
        show_overlay(levels); return;
    }
    if (setup_hint[0]) { show_overlay(setup_hint); return; }
    lv_obj_add_flag(overlay,LV_OBJ_FLAG_HIDDEN);
    if (!current.id[0]) {
        lv_label_set_text(choice,"");
        lv_label_set_text(footer,"");
        return;
    }
    char buf[220];
    if (voice_hint[0]) snprintf(buf,sizeof(buf),"%s",voice_hint);
    else if (sending) snprintf(buf,sizeof(buf),"正在提交");
    else if (reading) snprintf(buf,sizeof(buf),"阅读全文");
    else if (current.count) snprintf(buf,sizeof(buf),"%d/%d   %s",selected+1,current.count,current.options[selected]);
    else snprintf(buf,sizeof(buf),"OK  收起消息");
    lv_label_set_text(choice,buf);
    lv_label_set_text(footer,reading ? "上下翻页   OK 返回" :
                      current.count ? "上下选择   OK 提交" : current.voice ? "长按 OK 说话" :
                      dot_narration_enabled() ? "长按上键重播" : "上下翻页");
}

static void on_key(bsp_btn_t key,bsp_btn_ev_t event,void *unused)
{
    if (key==BSP_BTN_OK && (event==BSP_BTN_PRESS || event==BSP_BTN_RELEASE))
        atomic_store(&ok_held,event==BSP_BTN_PRESS);
    if (event==BSP_BTN_CLICK || event==BSP_BTN_DOUBLE || event==BSP_BTN_LONG) {
        key_event_t k={key,event};
        xQueueSend(keys,&k,0);
    }
}

static void input(lv_timer_t *timer)
{
    key_event_t k;
    while (xQueueReceive(keys,&k,0)==pdTRUE) {
        if (recording) continue;
        if (resetting) continue;
        if (confirm_reset) {
            if (k.key==BSP_BTN_OK && k.event==BSP_BTN_LONG) {
                resetting=true; confirm_reset=false; controls(); dot_request_reset();
            } else if (k.key==BSP_BTN_OK && (k.event==BSP_BTN_CLICK || k.event==BSP_BTN_DOUBLE)) {
                confirm_reset=false; controls();
            }
            continue;
        }
        if (setup_hint[0]) { if(k.key==BSP_BTN_OK && k.event==BSP_BTN_CLICK) setup_hint[0]=0; controls(); continue; }
        if (k.key==BSP_BTN_OK && k.event==BSP_BTN_DOUBLE) {
            settings=!settings; controls(); continue;
        }
        if (settings) {
            if (k.event==BSP_BTN_CLICK) {
                if (k.key==BSP_BTN_OK) setting=(dot_setting_t)dot_move(setting,1,DOT_SETTING_COUNT);
                else if (setting==DOT_RESET) confirm_reset=k.key==BSP_BTN_UP;
                else dot_adjust(setting,k.key==BSP_BTN_UP ? 1 : -1);
            }
            controls(); continue;
        }
        if (!current.id[0] || sending) continue;
        if (k.event==BSP_BTN_LONG) {
            if (k.key==BSP_BTN_DOWN) reading=!reading;
            if (k.key==BSP_BTN_UP && dot_narration_enabled()) { bool play=true; xQueueOverwrite(replays,&play); }
            if (k.key==BSP_BTN_OK && current.voice && atomic_load(&ok_held)) {
                recording=xQueueSend(recordings,current.id,0)==pdTRUE;
                if(recording) strlcpy(voice_hint,"准备录音…",sizeof(voice_hint));
            }
        } else if (k.key==BSP_BTN_OK) {
            if (reading) reading=false;
            else {
                dot_answer_t answer={.index=current.count ? selected : -1};
                strlcpy(answer.id,current.id,sizeof(answer.id));
                sending=xQueueSend(answers,&answer,0)==pdTRUE;
            }
        } else {
            int step=k.key==BSP_BTN_UP ? -1 : 1;
            if (reading || !current.count) lv_obj_scroll_by(viewport,0,-step*90,LV_ANIM_OFF);
            else selected=dot_move(selected,step,current.count);
        }
        controls();
    }
}

void dot_screen_start(void)
{
    keys=xQueueCreate(8,sizeof(key_event_t));
    answers=xQueueCreate(1,sizeof(dot_answer_t));
    replays=xQueueCreate(1,sizeof(bool));
    recordings=xQueueCreate(1,34);
    configASSERT(keys && answers && replays && recordings);
    if (!bsp_lvgl_lock(0)) abort();
    lv_obj_t *screen=lv_screen_active();
    lv_obj_set_style_bg_color(screen,lv_color_hex(0x101c25),0);
    lv_obj_remove_flag(screen,LV_OBJ_FLAG_SCROLLABLE);
    dot=lv_obj_create(screen);
    lv_obj_remove_style_all(dot);
    lv_obj_set_pos(dot,20,29);
    lv_obj_set_size(dot,13,13);
    lv_obj_set_style_radius(dot,LV_RADIUS_CIRCLE,0);
    lv_obj_set_style_bg_opa(dot,LV_OPA_COVER,0);
    badge=label(screen,44,17,175,0xa4efd8);
    source=label(screen,18,52,204,0x93aeb9);
    lv_label_set_long_mode(source,LV_LABEL_LONG_MODE_SCROLL_CIRCULAR);
    viewport=lv_obj_create(screen);
    lv_obj_remove_style_all(viewport);
    lv_obj_set_pos(viewport,18,96);
    lv_obj_set_size(viewport,204,111);
    lv_obj_set_scroll_dir(viewport,LV_DIR_VER);
    body=label(viewport,0,0,199,0xf1f6f4);
    choice=label(screen,18,210,204,0xffcd78);
    lv_label_set_long_mode(choice,LV_LABEL_LONG_MODE_SCROLL_CIRCULAR);
    footer=label(screen,16,244,208,0xafd0cd);
    lv_obj_set_style_text_align(footer,LV_TEXT_ALIGN_CENTER,0);
    menu_hint=label(screen,16,278,208,0xafd0cd);
    lv_obj_set_style_text_align(menu_hint,LV_TEXT_ALIGN_CENTER,0);
    overlay=lv_obj_create(screen);
    lv_obj_set_pos(overlay,8,38); lv_obj_set_size(overlay,224,236);
    lv_obj_set_style_pad_all(overlay,9,0);
    lv_obj_set_style_bg_color(overlay,lv_color_hex(0x182c38),0);
    lv_obj_set_style_bg_opa(overlay,LV_OPA_COVER,0);
    overlay_text=label(overlay,0,0,194,0xe2f5e9);
    lv_obj_add_flag(overlay,LV_OBJ_FLAG_HIDDEN);
    lv_timer_create(input,40,NULL);
    bsp_lvgl_unlock();
    ESP_ERROR_CHECK(bsp_button_init(on_key,NULL));
}

void dot_screen(const dot_card_t *card,const char *connection)
{
    if (!bsp_lvgl_lock(0)) return;
    const char *id=card ? card->id : "";
    if (!strcmp(last_connection,connection) && !strcmp(current.id,id)) {
        bsp_lvgl_unlock();
        return;
    }
    strlcpy(last_connection,connection,sizeof(last_connection));
    if (!card || strcmp(current.id,id) || current.count!=card->count) {
        memset(&current,0,sizeof(current));
        if (card) current=*card;
        selected=0; sending=false; reading=false; voice_hint[0]=0;
        lv_obj_scroll_to_y(viewport,0,LV_ANIM_OFF);
    }
    const char *state=connection;
    unsigned color=0x77ddba;
    if (card && card->id[0]) {
        if (!strcmp(card->kind,"failed")) {state="遇到问题";color=0xff8b78;}
        else if (!strcmp(card->kind,"ask")) {state="等你选择";color=0xffcd78;}
        else if (!strcmp(card->kind,"done")) state="回合完成";
        else state="会话提醒";
    }
    lv_obj_set_style_bg_color(dot,lv_color_hex(color),0);
    lv_label_set_text(badge,state);
    lv_label_set_text(source,card && card->id[0] ? card->source : "Codex / Passport");
    lv_label_set_text(body,card && card->id[0] ? card->text :
        !strcmp(connection,"已连接") ? "正在等候 Codex 消息。" :
        !strcmp(connection,"请通过 USB 配对") ? "连接电脑后，运行配对脚本以设置无线网络。" : "正在连接你的电脑。");
    controls();
    bsp_lvgl_unlock();
}

bool dot_take_answer(dot_answer_t *answer) { return xQueueReceive(answers,answer,0)==pdTRUE; }
bool dot_take_replay(void) { bool v; return xQueueReceive(replays,&v,0)==pdTRUE; }
bool dot_answer_pending(void) { return uxQueueMessagesWaiting(answers)>0; }

bool dot_take_record(char id[34]) { return xQueueReceive(recordings,id,0)==pdTRUE; }
bool dot_record_pending(void) { return uxQueueMessagesWaiting(recordings)>0; }
bool dot_record_held(void) { return atomic_load(&ok_held); }
void dot_voice_message(const char *id,const char *message)
{
    if (!bsp_lvgl_lock(0)) return;
    if (!strcmp(id,current.id)) { strlcpy(voice_hint,message,sizeof(voice_hint)); controls(); }
    bsp_lvgl_unlock();
}
void dot_voice_idle(void)
{
    if (!bsp_lvgl_lock(0)) return;
    recording=false; controls(); bsp_lvgl_unlock();
}
void dot_setup_hint(const char *text)
{
    if (!bsp_lvgl_lock(0)) return;
    if (!confirm_reset && !resetting) {
        strlcpy(setup_hint,text,sizeof(setup_hint));
        settings=false;
        controls();
    }
    bsp_lvgl_unlock();
}
void dot_reset_failed(void)
{
    if (!bsp_lvgl_lock(0)) return;
    resetting=false;
    settings=false;
    strlcpy(setup_hint,"重置失败，请重试。",sizeof(setup_hint));
    controls();
    bsp_lvgl_unlock();
}
