#include "passport.h"
#include <string.h>

dot_card_audio_t dot_card_audio(const char *kind, bool narration, bool new_card, bool replay)
{
    if ((!new_card && !replay) || !kind[0] || strcmp(kind,"compose")==0) return DOT_AUDIO_NONE;
    if (narration) return DOT_AUDIO_NARRATE;
    return new_card ? DOT_AUDIO_CUE : DOT_AUDIO_NONE;
}

uint16_t dot_valid_speech_rate(int percent)
{
    return percent >= 100 && percent <= 300 && percent % 50 == 0 ? percent : 100;
}

uint16_t dot_step_speech_rate(int percent, int step)
{
    int next = dot_valid_speech_rate(percent) + step * 50;
    return next < 100 ? 100 : (next > 300 ? 300 : next);
}

bool dot_record_cue_due(unsigned captured_bytes, uint32_t elapsed_ms)
{
    const unsigned delay_ms = 500;
    const unsigned pcm_bytes_per_ms = 32;  // 16 kHz, 16-bit mono
    return elapsed_ms >= delay_ms && captured_bytes >= delay_ms * pcm_bytes_per_ms;
}

int dot_step_level(int value, int direction, bool brightness)
{
    int minimum = brightness ? 10 : 0;
    value += direction * 10;
    return value < minimum ? minimum : (value > 100 ? 100 : value);
}

int dot_move(int selected, int step, int count)
{
    if (count <= 1) return 0;
    return (selected + count + step) % count;
}
