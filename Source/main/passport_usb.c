#include "passport.h"
#include "driver/usb_serial_jtag.h"
#include "esp_system.h"
#include "nvs.h"
#include "cJSON.h"
#include "freertos/task.h"
#include "lwip/inet.h"
#include <string.h>
#include <ctype.h>
#include <stdio.h>

bool dot_load(dot_pair_t *pair)
{
    nvs_handle_t nvs;
    if (nvs_open("codex_dot", NVS_READONLY, &nvs) != ESP_OK) return false;
    size_t size = sizeof(*pair);
    bool ok = nvs_get_blob(nvs, "pair_v1", pair, &size) == ESP_OK && size == sizeof(*pair);
    nvs_close(nvs);
    return ok;
}

static bool field(cJSON *obj, const char *name, char *dest, size_t size, bool empty)
{
    cJSON *v = cJSON_GetObjectItemCaseSensitive(obj, name);
    if (!cJSON_IsString(v)) return false;
    size_t len = strlen(v->valuestring);
    if (len >= size || (!empty && !len)) return false;
    memcpy(dest, v->valuestring, len + 1);
    return true;
}

static bool configure(const char *line)
{
    static dot_pair_t p;
    memset(&p, 0, sizeof(p));
    cJSON *j = cJSON_Parse(line);
    struct in_addr ip;
    bool ok = field(j,"ssid",p.ssid,sizeof(p.ssid),false) &&
        field(j,"password",p.password,sizeof(p.password),true) &&
        field(j,"host",p.host,sizeof(p.host),false) && inet_aton(p.host,&ip)==1 &&
        field(j,"key",p.key,sizeof(p.key),false) && strlen(p.key)==64 &&
        strspn(p.key,"0123456789abcdef")==64 &&
        field(j,"cert",p.cert,sizeof(p.cert),false) && strstr(p.cert,"-----END CERTIFICATE-----");
    cJSON_Delete(j);
    if (ok) ok=dot_store_pair(&p);
    memset(&p,0,sizeof(p));
    return ok;
}

static void usb_task(void *unused)
{
    static char line[4096];
    size_t len = 0;
    bool overflow = false;
    for (;;) {
        char ch;
        if (usb_serial_jtag_read_bytes(&ch,1,portMAX_DELAY)!=1) continue;
        if (ch=='\r') continue;
        if (ch!='\n') {
            if (len < sizeof(line)-1) line[len++]=ch;
            else overflow=true;
            continue;
        }
        line[len]=0;
        if (!overflow && !strncmp(line,"DOT-WEB ",8)) {
            char ip[16],pin[7],extra;
            struct in_addr address;
            if (sscanf(line+8,"%15[0-9.] %6[0-9]%c",ip,pin,&extra)==2 && strlen(pin)==6 && inet_aton(ip,&address)) {
                char hint[132];
                snprintf(hint,sizeof(hint),"浏览器配网\nhttps://%s:48322\n配网码 %s\nOK 关闭",ip,pin);
                dot_setup_hint(hint);
                usb_serial_jtag_write_bytes("DOT-WEB-OK\n",11,pdMS_TO_TICKS(300));
            }
        } else if (!overflow && !strcmp(line,"DOT-WEB-END")) {
            dot_setup_hint("");
        } else if (!overflow && !strncmp(line,"DOT1 ",5)) {
            bool ok=configure(line+5);
            const char *reply=ok ? "DOT-PAIRED\n" : "DOT-INVALID\n";
            usb_serial_jtag_write_bytes(reply,strlen(reply),pdMS_TO_TICKS(500));
            if (ok) { vTaskDelay(pdMS_TO_TICKS(400)); esp_restart(); }
        }
        memset(line,0,len);
        len=0;
        overflow=false;
    }
}

void dot_usb_start(void)
{
    usb_serial_jtag_driver_config_t cfg={.tx_buffer_size=512,.rx_buffer_size=4096};
    ESP_ERROR_CHECK(usb_serial_jtag_driver_install(&cfg));
    if (xTaskCreate(usb_task,"dot_pair",4096,NULL,3,NULL)!=pdPASS) abort();
}
