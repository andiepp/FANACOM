/* FANACOM - the QSPI flash (design 4.11). Every function returns 1 when it worked. */
#ifndef FLASH_H
#define FLASH_H
#include <stdint.h>

#define FLASH_SECTOR 0x10000u

int flash_init(void);
int flash_erase(uint32_t address, uint32_t length);              /* every 64 KB sector the range touches */
int flash_program(uint32_t address, const uint8_t *data, uint32_t length);
int flash_read(uint32_t address, uint8_t *data, uint32_t length);

#endif
