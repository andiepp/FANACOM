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
 *
 * Engine addresses and data: AnalogComputer.Engine.HardwareImage. The wrapper (fanacom_top.v) maps
 * engine address a to byte address 8a: low word at +0, high word at +4 (writing the high word sends both).
 */
#include <stdint.h>
#include "xparameters.h"
#include "xuartps.h"
#include "xil_io.h"
#include "xtime_l.h"

#define FIRMWARE_VERSION 0x00010000u          /* 1.0 */
#define BAUD             921600u
#define SOF              0xA5u
#define MAX_PAYLOAD      65000u
#define CAPTURE_SAMPLES  4096u
#define ENGINE           0x43C00000u
#define WRAPPER          (ENGINE + 0x80000u)

enum { OK = 0, BAD_CRC = 1, UNKNOWN = 2, BAD_LENGTH = 3, BAD_ADDRESS = 4 };

static XUartPs uart;
static uint8_t rx[MAX_PAYLOAD + 8];
static uint8_t tx[MAX_PAYLOAD + 8];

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
    for (uint32_t k = 0; k < n + 6; k++)
        XUartPs_SendByte(XPAR_PS7_UART_0_BASEADDR, tx[k]);
}

static void answer(uint8_t cmd, uint8_t status)
{
    tx[4] = status;
    send(cmd, 1);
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

    /* a message: SOF, then command, length and payload into rx, then the CRC; a pause of more than
       50 ms inside a message starts over (a host that went away) */
    uint32_t got = 0, need = 0;
    XTime last = 0, now;
    for (;;) {
        if (!XUartPs_IsReceiveData(XPAR_PS7_UART_0_BASEADDR))
            continue;
        uint8_t b = XUartPs_ReadReg(XPAR_PS7_UART_0_BASEADDR, XUARTPS_FIFO_OFFSET);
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
