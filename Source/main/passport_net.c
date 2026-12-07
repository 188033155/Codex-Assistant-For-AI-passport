#include "passport.h"
#include "bsp_audio.h"
#include "esp_event.h"
#include "esp_netif.h"
#include "esp_wifi.h"
#include "esp_tls.h"
#include "freertos/event_groups.h"
#include "freertos/task.h"
#include "cJSON.h"
#include "lwip/inet.h"
#include "lwip/sockets.h"
#include <string.h>
#include <stdio.h>

static EventGroupHandle_t wifi;
static dot_card_t card;
static char json_buffer[6400];
static bool audio_ready;
static int applied_volume = -1;
static int16_t samples[512];

static bool prepare_audio(void)
{
    int desired=dot_volume();
    if (!audio_ready) {
        if (bsp_audio_init()!=ESP_OK) return false;
        bsp_audio_set_volume(desired);
        audio_ready=bsp_audio_set_format(16000,16,1)==ESP_OK;
        if (!audio_ready) return false;
    } else if (applied_volume!=desired) {
        bsp_audio_set_volume(desired);
    }
    applied_volume=desired;
    return true;
}

static void wifi_event(void *arg, esp_event_base_t base, int32_t id, void *data)
{
    if (base==IP_EVENT) xEventGroupSetBits(wifi,1);
    else if (id==WIFI_EVENT_STA_DISCONNECTED) xEventGroupClearBits(wifi,1);
}

static bool transfer(esp_tls_t *tls, void *data, size_t size, bool writing)
{
    char *p=data;
    while (size) {
        ssize_t n=writing ? esp_tls_conn_write(tls,p,size) : esp_tls_conn_read(tls,p,size);
        if (n<=0) return false;
        size-=n;
        p+=n;
    }
    return true;
}

// A length prefix also allows PCM to be streamed without allocating an audio file.
static cJSON *exchange(esp_tls_t *tls,char *message)
{
    uint32_t len=htonl(strlen(message));
    if (!transfer(tls,&len,4,true) || !transfer(tls,message,strlen(message),true) ||
        !transfer(tls,&len,4,false)) return NULL;
    len=ntohl(len);
    if (!len || len>=sizeof(json_buffer) || !transfer(tls,json_buffer,len,false)) return NULL;
    json_buffer[len]=0;
    return cJSON_Parse(json_buffer);
}

static bool copy_string(char *dst,size_t size,const cJSON *j)
{
    if (!cJSON_IsString(j) || strlen(j->valuestring)>=size) return false;
    strcpy(dst,j->valuestring);
    return true;
}

static bool decode_card(cJSON *obj)
{
    memset(&card,0,sizeof(card));
    if (cJSON_IsNull(obj)) return true;
    card.voice=cJSON_IsTrue(cJSON_GetObjectItem(obj,"voice"));
    cJSON *opts=cJSON_GetObjectItem(obj,"options");
    if (!cJSON_IsArray(opts) || (card.count=cJSON_GetArraySize(opts))>DOT_OPTIONS ||
        !copy_string(card.id,sizeof(card.id),cJSON_GetObjectItem(obj,"id")) ||
        strlen(card.id)!=32 || strspn(card.id,"0123456789abcdef")!=32 ||
        !copy_string(card.kind,sizeof(card.kind),cJSON_GetObjectItem(obj,"kind")) ||
        !copy_string(card.source,sizeof(card.source),cJSON_GetObjectItem(obj,"source")) ||
        !copy_string(card.text,sizeof(card.text),cJSON_GetObjectItem(obj,"text"))) return false;
    for (int i=0;i<card.count;i++)
        if (!copy_string(card.options[i],sizeof(card.options[i]),cJSON_GetArrayItem(opts,i))) return false;
    return true;
}

static cJSON *receive_json(esp_tls_t *tls)
{
    uint32_t size;
    if (!transfer(tls,&size,4,false)) return NULL;
    size=ntohl(size);
    if (!size || size>=sizeof(json_buffer) || !transfer(tls,json_buffer,size,false)) return NULL;
    json_buffer[size]=0;
    return cJSON_Parse(json_buffer);
}

static bool speak(esp_tls_t *tls,const dot_pair_t *pair)
{
    int offset=0;
    bool interrupted=false;
    do {
        if (!dot_narration_enabled()) return true;
        char request[225];
        snprintf(request,sizeof(request),"{\"op\":\"audio\",\"key\":\"%s\",\"id\":\"%s\",\"offset\":%d,\"speechRate\":%u}",
                 pair->key,card.id,offset,(unsigned)dot_speech_rate());
        cJSON *reply=exchange(tls,request);
        if (!reply) return false;
        cJSON *part=cJSON_GetObjectItem(reply,"next"), *length=cJSON_GetObjectItem(reply,"bytes");
        int next=cJSON_IsNumber(part) ? part->valueint : -1;
        int bytes=cJSON_IsNumber(length) ? length->valueint : -1;
        cJSON_Delete(reply);
        if(bytes<0 || bytes>2000000 || bytes%2 || (next!=-1 && next<=offset)) return false;
        if (!bytes) { dot_voice_message(card.id,"此段未生成语音"); return true; }
        while(bytes) {
            size_t n=bytes>(int)sizeof(samples) ? sizeof(samples) : (size_t)bytes;
            if (!transfer(tls,samples,n,false)) return false;
            interrupted=interrupted || !dot_narration_enabled() || dot_answer_pending() || dot_record_pending();
            if (!interrupted && (!prepare_audio() || bsp_audio_write(samples,n)!=ESP_OK)) {
                dot_voice_message(card.id,"播放失败"); interrupted=true;
            }
            bytes-=n;
        }
        offset=next;
    } while(offset>=0 && !interrupted);
    return true;
}

// One 48 ms, softly gated 1 kHz cue. Full-duplex RX keeps sampling during this short write.
static void play_short_cue(void)
{
    static const int16_t cycle[16]={0,2679,4950,6467,7000,6467,4950,2679,0,-2679,-4950,-6467,-7000,-6467,-4950,-2679};
    if (!dot_volume() || !prepare_audio()) return;
    for (unsigned block=0;block<2;block++) {
        for (unsigned i=0;i<384;i++) {
            unsigned pos=block*384+i;
            unsigned edge=pos<64 ? pos : (pos>703 ? 767-pos : 64);
            samples[i]=cycle[pos%16]*(int)edge/64;
        }
        if (bsp_audio_write(samples,384*sizeof(samples[0]))!=ESP_OK) return;
    }
}

static bool record_reply(esp_tls_t *tls,const dot_pair_t *pair,const char *id)
{
    if (!dot_record_held() || !card.voice || strcmp(id,card.id)) return true;
    if (!prepare_audio()) { dot_voice_message(id,"麦克风不可用");return true; }
    char request[196];
    snprintf(request,sizeof(request),"{\"op\":\"record\",\"key\":\"%s\",\"id\":\"%s\"}",pair->key,id);
    cJSON *reply=exchange(tls,request);
    if (!reply) return false;
    bool accepted=cJSON_IsTrue(cJSON_GetObjectItem(reply,"ready")); cJSON_Delete(reply);
    if(!accepted) {dot_voice_message(id,"此回复已过期");return true;}
    TickType_t capture_start=xTaskGetTickCount();
    bool cue_played=false;
    unsigned total=0; bool mic_ok=true;
    while(dot_record_held() && total+sizeof(samples)<=30*32000) {
        if(bsp_audio_read(samples,sizeof(samples))!=ESP_OK) { mic_ok=false;break; }
        uint32_t length=htonl(sizeof(samples));
        if(!transfer(tls,&length,4,true) || !transfer(tls,samples,sizeof(samples),true)) return false;
        total+=sizeof(samples);
        if (!cue_played && dot_record_held() && dot_record_cue_due(total,
            (uint32_t)((xTaskGetTickCount()-capture_start)*portTICK_PERIOD_MS))) {
            cue_played=true;
            play_short_cue();
            dot_voice_message(id,"正在录音，松开发送识别");
        }
    }
    // UINT32_MAX cancels a partial recording after a microphone failure.
    uint32_t end=mic_ok ? 0 : UINT32_MAX;
    if (!transfer(tls,&end,4,true)) return false;
    dot_voice_message(id,"正在识别中文");
    int socket_fd=-1;
    struct timeval recognition_timeout={.tv_sec=60}, normal_timeout={.tv_sec=6};
    if (esp_tls_get_conn_sockfd(tls,&socket_fd)==ESP_OK)
        setsockopt(socket_fd,SOL_SOCKET,SO_RCVTIMEO,&recognition_timeout,sizeof(recognition_timeout));
    reply=receive_json(tls);
    if (socket_fd>=0) setsockopt(socket_fd,SOL_SOCKET,SO_RCVTIMEO,&normal_timeout,sizeof(normal_timeout));
    if (!reply) return false;
    const cJSON *error=cJSON_GetObjectItem(reply,"error");
    dot_voice_message(id,cJSON_IsString(error) ? error->valuestring : "请确认识别文字");
    cJSON_Delete(reply);return true;
}

static void worker(void *arg)
{
    const dot_pair_t *pair=arg;
    esp_tls_cfg_t cfg={.cacert_buf=(const unsigned char *)pair->cert,.cacert_bytes=strlen(pair->cert)+1,
                       .common_name="passport.local",.timeout_ms=6000};
    dot_answer_t pending={0};
    char last_card_id[34]="";
    for (;;) {
        if (!(xEventGroupGetBits(wifi)&1)) {
            dot_screen(NULL,"正在连接无线网络");
            esp_wifi_connect();
            if (!(xEventGroupWaitBits(wifi,1,pdFALSE,pdFALSE,pdMS_TO_TICKS(6000))&1)) continue;
        }
        esp_tls_t *tls=esp_tls_init();
        bool online=tls && esp_tls_conn_new_sync(pair->host,strlen(pair->host),48321,&cfg,tls)==1;
        while (online) {
            char request[230];
            if (!pending.id[0]) dot_take_answer(&pending);
            snprintf(request,sizeof(request),"{\"op\":\"sync\",\"version\":2,\"key\":\"%s\",\"id\":\"%s\",\"index\":%d}",pair->key,pending.id,pending.index);
            cJSON *reply=exchange(tls,request);
            online=reply && decode_card(cJSON_GetObjectItem(reply,"card"));
            cJSON_Delete(reply);
            if (!online) break;
            pending.id[0]=0;
            dot_screen(&card,"已连接");
            char record_id[34];
            if(dot_take_record(record_id)) {
                online=record_reply(tls,pair,record_id);
                if(!online) dot_voice_message(record_id,"录音连接中断");
                dot_voice_idle(); continue;
            }
            bool replay=dot_take_replay();
            if (card.id[0]) {
                bool new_card=strcmp(last_card_id,card.id)!=0;
                dot_card_audio_t audio=dot_card_audio(card.kind,dot_narration_enabled(),new_card,replay);
                if (new_card) strcpy(last_card_id,card.id);
                if (audio==DOT_AUDIO_CUE) play_short_cue();
                else if (audio==DOT_AUDIO_NARRATE) online=speak(tls,pair);
            }
            vTaskDelay(pdMS_TO_TICKS(450));
        }
        if (tls) esp_tls_conn_destroy(tls);
        dot_screen(NULL,"电脑暂时离线");
        vTaskDelay(pdMS_TO_TICKS(1800));
    }
}

void dot_net_start(const dot_pair_t *pair)
{
    wifi=xEventGroupCreate();
    configASSERT(wifi);
    ESP_ERROR_CHECK(esp_netif_init());
    ESP_ERROR_CHECK(esp_event_loop_create_default());
    if (!esp_netif_create_default_wifi_sta()) abort();
    wifi_init_config_t init=WIFI_INIT_CONFIG_DEFAULT();
    ESP_ERROR_CHECK(esp_wifi_init(&init));
    ESP_ERROR_CHECK(esp_wifi_set_storage(WIFI_STORAGE_RAM));
    ESP_ERROR_CHECK(esp_event_handler_register(WIFI_EVENT,WIFI_EVENT_STA_DISCONNECTED,wifi_event,NULL));
    ESP_ERROR_CHECK(esp_event_handler_register(IP_EVENT,IP_EVENT_STA_GOT_IP,wifi_event,NULL));
    wifi_config_t station={0};
    memcpy(station.sta.ssid,pair->ssid,strlen(pair->ssid));
    memcpy(station.sta.password,pair->password,strlen(pair->password));
    ESP_ERROR_CHECK(esp_wifi_set_mode(WIFI_MODE_STA));
    ESP_ERROR_CHECK(esp_wifi_set_config(WIFI_IF_STA,&station));
    ESP_ERROR_CHECK(esp_wifi_start());
    if (xTaskCreate(worker,"dot_lan",8192,(void *)pair,4,NULL)!=pdPASS) abort();
}
