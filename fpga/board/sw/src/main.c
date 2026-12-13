/*
 * FANACOM - the ARM program (design 5): bare metal on Cortex-A9 core 0. It carries the IDE's commands
 * from the USB serial port to the engine's registers on AXI GP0 and answers every one.
 *
 * A message, both ways:  0xA5, command, length (2 bytes), payload (length bytes), CRC (2 bytes)
 * Numbers are little-endian; the CRC is CRC-16/CCITT-FALSE (init 0xFFFF) over command, length and
 * payload. An answer has the command with bit 7 set, and its payload starts with a status byte.
 *
 *   0x01 hello          -> "FANA", wrapper version, engine clock Hz, firmware version (4 bytes each),
 *                          capture samples (2), largest payload (2)
 *   0x02 write          n x (engine address 2, data 8)
 *   0x03 read           n x (engine address 2)            -> n x data 8
 *   0x04 read block     address 2, count 2                -> count x low word 4 (address, address + 1, ...)
 *   0x05 reset engine
 *   0x06 write block    address 2, then n x data 4        (address, address + 1, ...; high words 0)
 *   0x07 read ranges    n x (address 2, count 2)          -> the low words of every range, one after the other
 *   0x08 stream         most samples 2 (0: all that fit)  -> lost in the FIFO 2, lost in the ring 2, count 2,
 *                                                            count x sample 8 (A, B, C, D: 16 bits each)
 *   0x09 stream start   decimation 4 (0: off)             empties the FIFO and the ring
 *   0x0A startup patch  1 begin: length 4 | 2 data: offset 4, bytes | 3 commit: CRC-32 4 (erase, program,
 *                       verify) | 4 clear | 5 info -> stored 1, length 4, CRC-32 4 | 6 run it now
 *
 * Firmware 1.1 (design 4.11): 4,000,000 baud; the stream (the wrapper's FIFO at engine address 0xF030,
 * emptied into a ring in DDR whenever the program waits); the startup patch in the QSPI flash at
 * 0xF00000, run at power-up: a header ("FPAT", version 1, length, CRC-32 of the records) and the engine
 * writes as records of command 0x02 (address 2, data 8).
 *
 * Engine addresses and data: AnalogComputer.Engine.HardwareImage. The wrapper (fanacom_top.v) maps
 * engine address a to byte address 8a: low word at +0, high word at +4 (writing the high word sends both).
 */
#include <stdint.h>
#include "xparameters.h"
#include "xuartps.h"
#include "xil_io.h"
#include "xtime_l.h"
#include "flash.h"

#define FIRMWARE_VERSION 0x00010001u          /* 1.1 */
#define BAUD             4000000u
#define SOF              0xA5u
#define MAX_PAYLOAD      65000u
#define CAPTURE_SAMPLES  4096u
#define ENGINE           0x43C00000u
#define WRAPPER          (ENGINE + 0x80000u)
#define STREAM           (ENGINE + 8 * 0xF030u)  /* status; the sample at + 8 (low word takes it out) */
#define RING             (1u << 20)               /* samples in DDR: 26 s at 40 kS/s */
#define PATCH_ADDR       0xF00000u
#define PATCH_MAX        0x100000u                /* header and records */
#define PATCH_MAGIC      0x54415046u              /* "FPAT" */
#define UART             XPAR_PS7_UART_0_BASEADDR

enum { OK = 0, BAD_CRC = 1, UNKNOWN = 2, BAD_LENGTH = 3, BAD_ADDRESS = 4, FLASH_FAILED = 5 };

static XUartPs uart;
static uint8_t rx[MAX_PAYLOAD + 8];
static uint8_t tx[MAX_PAYLOAD + 8];

/* the stream */
static uint64_t ring[RING];
static uint32_t ring_in, ring_out, ring_lost, fifo_lost;
static int streaming;

/* the startup patch: header (16 bytes) and records, as staged and as stored */
static uint8_t patch[PATCH_MAX];
static uint32_t patch_len;

/* takes the samples out of the wrapper's FIFO into the ring (whenever the program waits) */
static void drain(void)
{
    if (!streaming)
        return;
    uint32_t s = Xil_In32(STREAM);
    uint32_t n = s & 0x1FFF;
    if (n > 64)                                    /* a few at a time: a command's bytes keep coming */
        n = 64;
    fifo_lost = s >> 16;
    while (n--) {
        uint32_t lo = Xil_In32(STREAM + 8), hi = Xil_In32(STREAM + 12);
        if (ring_in - ring_out < RING)
            ring[ring_in++ & (RING - 1)] = (uint64_t)hi << 32 | lo;
        else if (ring_lost != 0xFFFF)
            ring_lost++;
    }
}

static uint32_t crc32(const uint8_t *p, uint32_t n)
{
    uint32_t c = 0xFFFFFFFFu;
    while (n--) {
        c ^= *p++;
        for (int k = 0; k < 8; k++)
            c = (c & 1) ? (c >> 1) ^ 0xEDB88320u : c >> 1;
    }
    return ~c;
}

static uint16_t crc16(const uint8_t *p, uint32_t n)
{
    uint16_t c = 0xFFFF;
    while (n--) {
        c ^= (uint16_t)(*p++) << 8;
        for (int k = 0; k < 8; k++)
            c = (c & 0x8000) ? (uint16_t)((c << 1) ^ 0x1021) : (uint16_t)(c << 1);
    }
    return c;
}

static uint16_t get16(const uint8_t *p) { return (uint16_t)(p[0] | p[1] << 8); }
static uint32_t get32(const uint8_t *p) { return p[0] | p[1] << 8 | p[2] << 16 | (uint32_t)p[3] << 24; }
static void put16(uint8_t *p, uint16_t v) { p[0] = (uint8_t)v; p[1] = (uint8_t)(v >> 8); }
static void put32(uint8_t *p, uint32_t v) { for (int k = 0; k < 4; k++) p[k] = (uint8_t)(v >> 8 * k); }

static void engine_write(uint32_t a, uint32_t lo, uint32_t hi)
{
    Xil_Out32(ENGINE + 8 * a, lo);
    Xil_Out32(ENGINE + 8 * a + 4, hi);
}

static void send(uint8_t cmd, uint32_t n)      /* the payload is in tx + 4, n bytes */
{
    tx[0] = SOF;
    tx[1] = cmd | 0x80;
    put16(tx + 2, (uint16_t)n);
    put16(tx + 4 + n, crc16(tx + 1, n + 3));
    for (uint32_t k = 0; k < n + 6; k++) {
        while (XUartPs_IsTransmitFull(UART))
            drain();
        XUartPs_WriteReg(UART, XUARTPS_FIFO_OFFSET, tx[k]);
    }
}

static void answer(uint8_t cmd, uint8_t status)
{
    tx[4] = status;
    send(cmd, 1);
}

/* the stored patch's engine writes, after an engine reset; 1 when there was one */
static int run_patch(void)
{
    uint8_t h[16];
    if (!flash_read(PATCH_ADDR, h, 16) || get32(h) != PATCH_MAGIC || get32(h + 4) != 1)
        return 0;
    uint32_t len = get32(h + 8);
    if (len % 10 || len > PATCH_MAX - 16 || !flash_read(PATCH_ADDR + 16, patch + 16, len)
        || crc32(patch + 16, len) != get32(h + 12))
        return 0;
    Xil_Out32(WRAPPER + 12, 1);
    for (uint32_t k = 0; k < len; k += 10)
        engine_write(get16(patch + 16 + k), get32(patch + 18 + k), get32(patch + 22 + k));
    return 1;
}

static void startup_patch(const uint8_t *p, uint32_t n)
{
    uint8_t *o = tx + 5;
    if (n < 1) { answer(0x0A, BAD_LENGTH); return; }
    switch (p[0]) {
    case 1:                                        /* begin: the records' length */
        if (n != 5 || get32(p + 1) % 10 || get32(p + 1) > PATCH_MAX - 16) { answer(0x0A, BAD_LENGTH); return; }
        patch_len = get32(p + 1);
        answer(0x0A, OK);
        return;
    case 2: {                                      /* data at an offset into the records */
        if (n < 5) { answer(0x0A, BAD_LENGTH); return; }
        uint32_t at = get32(p + 1), k = n - 5;
        if (at + k > patch_len) { answer(0x0A, BAD_ADDRESS); return; }
        for (uint32_t i = 0; i < k; i++)
            patch[16 + at + i] = p[5 + i];
        answer(0x0A, OK);
        return;
    }
    case 3: {                                      /* commit: erase, program, read back */
        if (n != 5) { answer(0x0A, BAD_LENGTH); return; }
        uint32_t crc = crc32(patch + 16, patch_len);
        if (crc != get32(p + 1)) { answer(0x0A, BAD_CRC); return; }
        put32(patch, PATCH_MAGIC);
        put32(patch + 4, 1);
        put32(patch + 8, patch_len);
        put32(patch + 12, crc);
        uint32_t total = 16 + patch_len;
        if (!flash_erase(PATCH_ADDR, total) || !flash_program(PATCH_ADDR, patch, total)) { answer(0x0A, FLASH_FAILED); return; }
        for (uint32_t at = 0; at < total; at += 256) {
            uint8_t back[256];
            uint32_t k = total - at < 256 ? total - at : 256;
            if (!flash_read(PATCH_ADDR + at, back, k)) { answer(0x0A, FLASH_FAILED); return; }
            for (uint32_t i = 0; i < k; i++)
                if (back[i] != patch[at + i]) { answer(0x0A, FLASH_FAILED); return; }
        }
        answer(0x0A, OK);
        return;
    }
    case 4:                                        /* clear: the header's sector */
        answer(0x0A, flash_erase(PATCH_ADDR, 16) ? OK : FLASH_FAILED);
        return;
    case 5: {                                      /* info */
        uint8_t h[16];
        if (!flash_read(PATCH_ADDR, h, 16)) { answer(0x0A, FLASH_FAILED); return; }
        int stored = get32(h) == PATCH_MAGIC && get32(h + 4) == 1 && get32(h + 8) <= PATCH_MAX - 16;
        o[0] = (uint8_t)stored;
        put32(o + 1, stored ? get32(h + 8) : 0);
        put32(o + 5, stored ? get32(h + 12) : 0);
        tx[4] = OK;
        send(0x0A, 10);
        return;
    }
    case 6:                                        /* run the stored patch now, as at power-up */
        answer(0x0A, run_patch() ? OK : FLASH_FAILED);
        return;
    default:
        answer(0x0A, UNKNOWN);
        return;
    }
}

static void execute(uint8_t cmd, const uint8_t *p, uint32_t n)
{
    uint8_t *o = tx + 5;
    switch (cmd) {
    case 0x01:
        put32(o, Xil_In32(WRAPPER));
        put32(o + 4, Xil_In32(WRAPPER + 4));
        put32(o + 8, Xil_In32(WRAPPER + 8));
        put32(o + 12, FIRMWARE_VERSION);
        put16(o + 16, CAPTURE_SAMPLES);
        put16(o + 18, MAX_PAYLOAD);
        tx[4] = OK;
        send(cmd, 21);
        return;
    case 0x02:
        if (n % 10) { answer(cmd, BAD_LENGTH); return; }
        for (uint32_t k = 0; k < n; k += 10)
            engine_write(get16(p + k), get32(p + k + 2), get32(p + k + 6));
        answer(cmd, OK);
        return;
    case 0x03:
        if (n % 2 || n / 2 * 8 + 1 > MAX_PAYLOAD) { answer(cmd, BAD_LENGTH); return; }
        for (uint32_t k = 0; k < n / 2; k++) {
            uint32_t a = get16(p + 2 * k);
            put32(o + 8 * k, Xil_In32(ENGINE + 8 * a));          /* the low word first: it reads the engine */
            put32(o + 8 * k + 4, Xil_In32(ENGINE + 8 * a + 4));
        }
        tx[4] = OK;
        send(cmd, n / 2 * 8 + 1);
        return;
    case 0x04: {
        if (n != 4) { answer(cmd, BAD_LENGTH); return; }
        uint32_t a = get16(p), count = get16(p + 2);
        if (count * 4 + 1 > MAX_PAYLOAD) { answer(cmd, BAD_LENGTH); return; }
        if (a + count > 0x10000) { answer(cmd, BAD_ADDRESS); return; }
        for (uint32_t k = 0; k < count; k++)
            put32(o + 4 * k, Xil_In32(ENGINE + 8 * (a + k)));
        tx[4] = OK;
        send(cmd, count * 4 + 1);
        return;
    }
    case 0x05:
        Xil_Out32(WRAPPER + 12, 1);
        streaming = 0;                             /* the reset turned the stream off */
        ring_in = ring_out = ring_lost = fifo_lost = 0;
        answer(cmd, OK);
        return;
    case 0x06: {
        if (n < 2 || (n - 2) % 4) { answer(cmd, BAD_LENGTH); return; }
        uint32_t a = get16(p), count = (n - 2) / 4;
        if (a + count > 0x10000) { answer(cmd, BAD_ADDRESS); return; }
        for (uint32_t k = 0; k < count; k++)
            engine_write(a + k, get32(p + 2 + 4 * k), 0);
        answer(cmd, OK);
        return;
    }
    case 0x07: {
        if (n % 4) { answer(cmd, BAD_LENGTH); return; }
        uint32_t total = 0;
        for (uint32_t k = 0; k < n; k += 4) {
            uint32_t a = get16(p + k), count = get16(p + k + 2);
            if (a + count > 0x10000) { answer(cmd, BAD_ADDRESS); return; }
            total += count;
        }
        if (total * 4 + 1 > MAX_PAYLOAD) { answer(cmd, BAD_LENGTH); return; }
        for (uint32_t k = 0; k < n; k += 4) {
            uint32_t a = get16(p + k), count = get16(p + k + 2);
            for (uint32_t i = 0; i < count; i++, o += 4)
                put32(o, Xil_In32(ENGINE + 8 * (a + i)));
        }
        tx[4] = OK;
        send(cmd, total * 4 + 1);
        return;
    }
    case 0x08: {
        if (n != 2) { answer(cmd, BAD_LENGTH); return; }
        drain();
        uint32_t most = get16(p), fit = (MAX_PAYLOAD - 7) / 8, have = ring_in - ring_out;
        if (most == 0 || most > fit)
            most = fit;
        uint32_t k = have < most ? have : most;
        put16(o, (uint16_t)(fifo_lost > 0xFFFF ? 0xFFFF : fifo_lost));
        put16(o + 2, (uint16_t)ring_lost);
        put16(o + 4, (uint16_t)k);
        for (uint32_t i = 0; i < k; i++) {
            uint64_t s = ring[ring_out++ & (RING - 1)];
            put32(o + 6 + 8 * i, (uint32_t)s);
            put32(o + 10 + 8 * i, (uint32_t)(s >> 32));
        }
        tx[4] = OK;
        send(cmd, 7 + 8 * k);
        return;
    }
    case 0x09:
        if (n != 4) { answer(cmd, BAD_LENGTH); return; }
        engine_write(0xF030, get32(p), 0);
        ring_in = ring_out = ring_lost = fifo_lost = 0;
        streaming = get32(p) != 0;
        answer(cmd, OK);
        return;
    case 0x0A:
        startup_patch(p, n);
        return;
    default:
        answer(cmd, UNKNOWN);
        return;
    }
}

int main(void)
{
    XUartPs_Config *cfg = XUartPs_LookupConfig(XPAR_XUARTPS_0_DEVICE_ID);
    XUartPs_CfgInitialize(&uart, cfg, cfg->BaseAddress);
    XUartPs_SetBaudRate(&uart, BAUD);
    flash_init();
    run_patch();                                   /* a stored patch starts computing at once */

    /* a message: SOF, then command, length and payload into rx, then the CRC; a pause of more than
       50 ms inside a message starts over (a host that went away) */
    uint32_t got = 0, need = 0;
    XTime last = 0, now;
    for (;;) {
        if (!XUartPs_IsReceiveData(UART)) {
            drain();
            continue;
        }
        uint8_t b = XUartPs_ReadReg(UART, XUARTPS_FIFO_OFFSET);
        XTime_GetTime(&now);
        if (got > 0 && now - last > COUNTS_PER_SECOND / 20)
            got = 0;
        last = now;
        if (got == 0) {
            if (b == SOF) { rx[0] = b; got = 1; need = 4; }
            continue;
        }
        rx[got++] = b;
        if (got == 4) {
            uint32_t len = get16(rx + 2);
            if (len > MAX_PAYLOAD) { answer(rx[1], BAD_LENGTH); got = 0; continue; }
            need = 4 + len + 2;
        }
        if (got >= 4 && got == need) {
            uint32_t len = need - 6;
            if (crc16(rx + 1, len + 3) != get16(rx + 4 + len))
                answer(rx[1], BAD_CRC);
            else
                execute(rx[1], rx + 4, len);
            got = 0;
        }
    }
}
