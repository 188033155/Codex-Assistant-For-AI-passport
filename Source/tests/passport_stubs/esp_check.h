#pragma once
#include <assert.h>
#include "esp_err.h"
#define ESP_ERROR_CHECK(call) assert((call) == ESP_OK)
