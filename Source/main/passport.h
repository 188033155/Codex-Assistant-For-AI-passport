#pragma once
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#define DOT_OPTIONS 5
typedef struct {
    char id[34];
    char kind[12];
    char source[100];
    char text[1800];
    char options[DOT_OPTIONS][160];
    int count;
    bool voice;
} dot_card_t;

typedef struct { char id[34]; int index; } dot_answer_t;
typedef enum { DOT_BRIGHTNESS, DOT_VOLUME, DOT_SPEECH_RATE, DOT_NARRATION, DOT_RESET, DOT_SETTING_COUNT } dot_setting_t;
typedef enum { DOT_AUDIO_NONE, DOT_AUDIO_CUE, DOT_AUDIO_NARRATE } dot_card_audio_t;
typedef struct {
    char ssid[33], password[64], host[65], key[65], cert[2300];
} dot_pair_t;

void dot_screen_start(void);
void dot_screen(const dot_card_t *card, const char *connection);
bool dot_take_answer(dot_answer_t *answer);
bool dot_take_replay(void);
void dot_net_start(const dot_pair_t *pair);
void dot_usb_start(void);
void dot_settings_init(void);
uint8_t dot_brightness(void);
uint8_t dot_volume(void);
uint16_t dot_speech_rate(void);
bool dot_narration_enabled(void);
dot_card_audio_t dot_card_audio(const char *kind, bool narration, bool new_card, bool replay);
uint16_t dot_valid_speech_rate(int percent);
uint16_t dot_step_speech_rate(int percent, int step);
bool dot_store_pair(const dot_pair_t *pair);
void dot_request_reset(void);
void dot_reset_failed(void);
bool dot_record_cue_due(unsigned captured_bytes, uint32_t elapsed_ms);
void dot_adjust(dot_setting_t setting, int step);
bool dot_take_record(char id[34]);
bool dot_record_held(void);
void dot_voice_message(const char *id,const char *message);
void dot_voice_idle(void);
void dot_setup_hint(const char *text);
bool dot_load(dot_pair_t *pair);
int dot_move(int selected, int step, int count);
bool dot_answer_pending(void);
bool dot_record_pending(void);
int dot_step_level(int value, int direction, bool brightness);
