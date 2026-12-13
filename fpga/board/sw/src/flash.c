/*
 * FANACOM - the QSPI flash (design 4.11): erase, program and read through the PS QSPI controller in
 * I/O mode, polled. The flash on the Arty Z7 takes 64 KB sector erases and 256-byte page programs.
 */
#include <string.h>
#include "flash.h"
#include "xparameters.h"
#include "xqspips.h"
#include "xtime_l.h"

#define WRITE_ENABLE  0x06
#define READ_STATUS   0x05
#define SECTOR_ERASE  0xD8
#define PAGE_PROGRAM  0x02
#define READ_DATA     0x03
#define PAGE          256u
#define BUSY          0x01

static XQspiPs qspi;
static int ready;
static uint8_t out[4 + PAGE], in[4 + PAGE];

static void head(uint8_t cmd, uint32_t a)
{
    out[0] = cmd;
    out[1] = (uint8_t)(a >> 16);
    out[2] = (uint8_t)(a >> 8);
    out[3] = (uint8_t)a;
}

/* a transfer with a receive buffer clocks dummy bytes after the command (reads); writes pass none */
static int transfer(uint32_t n, int receive)
{
    return XQspiPs_PolledTransfer(&qspi, out, receive ? in : NULL, n) == XST_SUCCESS;
}

static int write_enable(void)
{
    out[0] = WRITE_ENABLE;
    return transfer(1, 0);
}

static int wait_ready(uint32_t seconds)
{
    XTime start, now;
    XTime_GetTime(&start);
    do {
        out[0] = READ_STATUS;
        out[1] = 0;
        if (!transfer(2, 1))
            return 0;
        if (!(in[1] & BUSY))
            return 1;
        XTime_GetTime(&now);
    } while (now - start < (XTime)COUNTS_PER_SECOND * seconds);
    return 0;
}

int flash_init(void)
{
    XQspiPs_Config *cfg = XQspiPs_LookupConfig(XPAR_XQSPIPS_0_DEVICE_ID);
    if (!cfg || XQspiPs_CfgInitialize(&qspi, cfg, cfg->BaseAddress) != XST_SUCCESS)
        return 0;
    XQspiPs_SetOptions(&qspi, XQSPIPS_MANUAL_START_OPTION | XQSPIPS_FORCE_SSELECT_OPTION | XQSPIPS_HOLD_B_DRIVE_OPTION);
    XQspiPs_SetClkPrescaler(&qspi, XQSPIPS_CLK_PRESCALE_8);
    XQspiPs_SetSlaveSelect(&qspi);
    ready = 1;
    return 1;
}

int flash_erase(uint32_t a, uint32_t n)
{
    if (!ready)
        return 0;
    for (uint32_t s = a & ~(FLASH_SECTOR - 1); s < a + n; s += FLASH_SECTOR) {
        if (!write_enable())
            return 0;
        head(SECTOR_ERASE, s);
        if (!transfer(4, 0) || !wait_ready(4))
            return 0;
    }
    return 1;
}

int flash_program(uint32_t a, const uint8_t *p, uint32_t n)
{
    if (!ready)
        return 0;
    while (n) {
        uint32_t k = PAGE - (a % PAGE);            /* never across a page */
        if (k > n)
            k = n;
        if (!write_enable())
            return 0;
        head(PAGE_PROGRAM, a);
        memcpy(out + 4, p, k);
        if (!transfer(4 + k, 0) || !wait_ready(1))
            return 0;
        a += k;
        p += k;
        n -= k;
    }
    return 1;
}

int flash_read(uint32_t a, uint8_t *p, uint32_t n)
{
    if (!ready)
        return 0;
    while (n) {
        uint32_t k = n < PAGE ? n : PAGE;
        head(READ_DATA, a);
        memset(out + 4, 0, k);
        if (!transfer(4 + k, 1))
            return 0;
        memcpy(p, in + 4, k);
        a += k;
        p += k;
        n -= k;
    }
    return 1;
}
