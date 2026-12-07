#include "passport.h"
#include <assert.h>
#include <stdio.h>

int main(void)
{
    assert(dot_valid_speech_rate(0)==100 && dot_valid_speech_rate(125)==100);
    assert(dot_step_speech_rate(100,-1)==100 && dot_step_speech_rate(100,1)==150);
    assert(dot_step_speech_rate(150,-1)==100 && dot_step_speech_rate(150,1)==200);
    assert(dot_step_speech_rate(200,-1)==150 && dot_step_speech_rate(200,1)==250);
    assert(dot_step_speech_rate(250,1)==300 && dot_step_speech_rate(300,-1)==250);
    assert(dot_step_speech_rate(300,1)==300 && dot_valid_speech_rate(301)==100);
    assert(!dot_record_cue_due(16000,499));
    assert(!dot_record_cue_due(15999,500));
    assert(dot_record_cue_due(16000,500));
    assert(dot_record_cue_due(16384,512));
    assert(dot_move(DOT_VOLUME,1,DOT_SETTING_COUNT)==DOT_SPEECH_RATE);
    assert(dot_move(DOT_SPEECH_RATE,1,DOT_SETTING_COUNT)==DOT_NARRATION);
    assert(dot_move(DOT_NARRATION,1,DOT_SETTING_COUNT)==DOT_RESET);
    const char *content_kinds[]={"done","ask","note","failed"};
    for (unsigned i=0;i<sizeof(content_kinds)/sizeof(content_kinds[0]);++i) {
        const char *kind=content_kinds[i];
        assert(dot_card_audio(kind,false,true,false)==DOT_AUDIO_CUE);
        assert(dot_card_audio(kind,false,false,false)==DOT_AUDIO_NONE);
        assert(dot_card_audio(kind,false,false,true)==DOT_AUDIO_NONE);
        assert(dot_card_audio(kind,true,true,false)==DOT_AUDIO_NARRATE);
        assert(dot_card_audio(kind,true,false,true)==DOT_AUDIO_NARRATE);
        assert(dot_card_audio(kind,true,false,false)==DOT_AUDIO_NONE);
    }
    assert(dot_card_audio("compose",false,true,false)==DOT_AUDIO_NONE);
    assert(dot_card_audio("compose",true,true,true)==DOT_AUDIO_NONE);
    assert(dot_card_audio("",false,true,false)==DOT_AUDIO_NONE);
    assert(dot_move(DOT_RESET,1,DOT_SETTING_COUNT)==DOT_BRIGHTNESS);
    assert(dot_step_level(30,1,false)==40);
    assert(dot_step_level(10,-1,false)==0);
    assert(dot_step_level(0,-1,false)==0);
    assert(dot_step_level(10,-1,true)==10);
    assert(dot_step_level(100,1,true)==100);
    for (int n = 0; n <= DOT_OPTIONS; ++n) {
        assert(dot_move(0, -1, n) == (n > 1 ? n - 1 : 0));
        assert(dot_move(n > 0 ? n - 1 : 0, 1, n) == 0);
        for (int i = 0; i < n; ++i)
            assert(dot_move(dot_move(i, 1, n), -1, n) == i);
    }
    puts("Passport selection and wraparound: PASS");
    return 0;
}
