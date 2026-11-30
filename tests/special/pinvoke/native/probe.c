#include <stdint.h>
#include <errno.h>
#include <stdlib.h>
#include <string.h>

int32_t add_i32(int32_t left, int32_t right) { return left + right; }
int32_t difference_i32(int32_t left, int32_t right) { return left - right; }
void increment_i32(int32_t *value) { ++*value; }
int32_t none_i32(int32_t value) { return value; }
int32_t ansi_i32(int32_t value) { return value; }
int32_t auto_i32(int32_t value) { return value; }
int32_t options_i32(int32_t value) { return value; }
int32_t set_error_i32(int32_t value) { errno = value; return -1; }
int32_t mode_i32(int32_t value) { return value; }
intptr_t intptr_identity(intptr_t value) { return value; }
uintptr_t uintptr_identity(uintptr_t value) { return value; }

int32_t check_utf16(const uint16_t *value) {
    if (!value) return -1;
    return value[0] == 0x65e5 && value[1] == 0xd83d && value[2] == 0xde00 && value[3] == 0;
}

int32_t check_utf8(const unsigned char *value) {
    if (!value) return -1;
    return value[0] == 0xe6 && value[1] == 0x97 && value[2] == 0xa5 &&
        value[3] == 0xf0 && value[4] == 0x9f && value[5] == 0x98 && value[6] == 0x80 && value[7] == 0;
}

static const uint16_t utf16_text[] = { 0x65e5, 0xd83d, 0xde00, 0 };
static const unsigned char utf8_text[] = { 0xe6, 0x97, 0xa5, 0xf0, 0x9f, 0x98, 0x80, 0 };
static const unsigned char utf8_replacement[] = { 0xe6, 0x97, 0xa5, 0xf0, 0x9f, 0x98, 0x80, '!', 0 };

// This runner is Unix-only: malloc/free are the CLR marshaller's allocation contract.
// Windows native producers must instead use CoTaskMemAlloc/CoTaskMemFree.
uint16_t *return_utf16(int32_t mode) {
    if (!mode) return NULL;
    uint16_t *value = malloc(sizeof(utf16_text));
    if (!value) abort();
    memcpy(value, utf16_text, sizeof(utf16_text));
    return value;
}

int32_t replace_utf8(unsigned char **value, int32_t mode) {
    // Accept both original and replacement text so each successive transition is observable.
    int32_t was_expected = !*value ? -1 :
        (strcmp((const char *)*value, (const char *)utf8_text) == 0 ||
            strcmp((const char *)*value, (const char *)utf8_replacement) == 0);
    if (mode == 2) return was_expected; // unchanged pointer: CLR retains its temporary's ownership
    free(*value); // native replacement owns releasing the incoming marshalled allocation
    *value = NULL;
    if (mode) {
        *value = malloc(sizeof(utf8_replacement));
        if (!*value) abort();
        memcpy(*value, utf8_replacement, sizeof(utf8_replacement));
    }
    return was_expected;
}

void out_utf16(uint16_t **value, int32_t mode) {
    // [Out] does not marshal the old managed value into this slot.
    if (*value != NULL) abort();
    *value = return_utf16(mode);
}

int32_t fill_utf16(uint16_t *value, int32_t capacity) {
    if (!value) return -1;
    // [Out] buffers need a defined terminated result even when the size is insufficient.
    if (capacity > 0) value[0] = 0;
    if (capacity < 4) return 0;
    memcpy(value, utf16_text, sizeof(utf16_text));
    return 3;
}

int32_t fill_utf8(unsigned char *value, int32_t capacity) {
    if (!value) return -1;
    if (capacity > 0) value[0] = 0;
    if (capacity < (int32_t)sizeof(utf8_text)) return 0;
    memcpy(value, utf8_text, sizeof(utf8_text));
    return 7;
}

int32_t append_utf16(uint16_t *value, int32_t capacity) {
    if (!value || capacity < 5 || value[0] != 'x' || value[1] != 0) return 0;
    memcpy(value + 1, utf16_text, sizeof(utf16_text));
    return 4;
}

const uint16_t *borrowed_utf16(void) { return utf16_text; }
