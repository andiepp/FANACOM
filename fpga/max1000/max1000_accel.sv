// FANACOM - the MAX1000's accelerometer, an ST LIS3DH on SPI (design/max1000-accelerometer.md).
//
// The chip is a slave in SPI mode 3: SPC high while idle, SDI and SDO change on SPC's falling edge
// and are taken on its rising edge; an address byte (bit 7 read, bit 6 the address counts up) and
// then data, MSB first. SPC = clk / 16 = 6.25 MHz (the chip allows 10 MHz). SDO is synchronised
// by two flip-flops and taken 12 clocks after SPC's falling edge at the unit's output (the chip's
// SDO is valid 50 ns after that edge and held 5 ns past the next one).
//
// After a reset the unit waits START_CLOCKS (the chip's boot, 5 ms), reads WHO_AM_I (0x0F); the
// chip is present when it reads 0x33, else the unit tries again after the same wait. It then
// writes CTRL_REG4 (0x23) = block data update, the full scale, high-resolution mode, and CTRL_REG1
// (0x20) = 0x97 (1.344 kHz, X, Y and Z on), and from then on reads STATUS_REG (0x27) alone every
// POLL_CLOCKS; when its bit 3 (ZYXDA) is set, the six output bytes (0x28 .. 0x2D) in one transfer.
// The chip updates the three axes one after the other and sets ZYXDA when all three are new (on the
// board a poll of the data alone saw changed bytes 2.15 times a reading), and it clears ZYXDA with the
// read of OUT_Z_H: read right after ZYXDA, the bytes are one whole reading, and the next one (744 us
// later) cannot come during the 9 us read. A cfg_we sets the full scale and writes CTRL_REG4 again.
//
// x, y, z: the readings, two's complement, left-justified in 16 bits (12 bits in high-resolution
// mode: +-full scale = +-32768); new_v: one clock when they changed; count: readings since the start.
`timescale 1ns / 1ps

module max1000_accel #(
    parameter int START_CLOCKS = 500000,        // 5 ms at 100 MHz
    parameter int POLL_CLOCKS  = 4096           // 41 us: the 1.344 kHz readings come within 41 us
) (
    input  logic        clk,
    input  logic        rst,
    input  logic        cfg_we,
    input  logic [1:0]  cfg_fs,                 // 0 +-2 g, 1 +-4 g, 2 +-8 g, 3 +-16 g
    output logic        cs = 1'b1,
    output logic        spc = 1'b1,
    output logic        sdi = 1'b0,
    input  logic        sdo,
    output logic        new_v = 1'b0,
    output logic [15:0] x = '0, y = '0, z = '0,
    output logic [15:0] count = '0,
    output logic [7:0]  who = '0,
    output logic        present = 1'b0,
    output logic        running = 1'b0,
    output logic [1:0]  fs = '0
);
    localparam logic [18:0] T_START = START_CLOCKS - 1, T_POLL = POLL_CLOCKS - 1;

    // ---- one transfer: CS low, nb bits (16 or 56) out of tx (16, then zeros), into rx -----------
    logic        go = 1'b0, busy = 1'b0, done = 1'b0;
    logic [6:0]  nb = '0, bi = '0;
    logic [3:0]  ph = '0;
    logic [15:0] tx = '0;
    logic [55:0] rx = '0;
    logic [1:0]  sd = 2'b00;
    logic        tail = 1'b0;                   // after the last bit: CS hold, then CS high
    logic [15:0] tx_n;                          // the transfer's first 16 bits (from the sequence)
    always_ff @(posedge clk) begin
        sd   <= {sd[0], sdo};
        done <= 1'b0;
        if (!busy) begin
            if (go) begin
                busy <= 1'b1;  cs <= 1'b0;  ph <= '0;  bi <= '0;  tail <= 1'b0;   // 8 clocks CS setup first
            end
        end else begin
            ph <= ph + 4'd1;
            if (!tail) begin
                if (ph == 4'd7) begin                       // SPC falls: the next bit out
                    spc <= 1'b0;  sdi <= tx[15];  tx <= {tx[14:0], 1'b0};
                end
                if (ph == 4'd15) spc <= 1'b1;               // SPC rises: the chip takes SDI
                if (ph == 4'd3 && bi != 0)                  // 12 clocks after the fall (2 in sync)
                    rx <= {rx[54:0], sd[1]};
                if (ph == 4'd15) begin
                    bi <= bi + 7'd1;
                    if (bi + 7'd1 == nb) tail <= 1'b1;
                end
            end else begin
                if (ph == 4'd3) rx <= {rx[54:0], sd[1]};     // the last bit
                if (ph == 4'd11) begin cs <= 1'b1;  busy <= 1'b0;  done <= 1'b1;  sdi <= 1'b0; end
            end
        end
        if (go && !busy) tx <= tx_n;
        if (rst) begin
            busy <= 1'b0;  cs <= 1'b1;  spc <= 1'b1;  sdi <= 1'b0;  done <= 1'b0;
        end
    end

    // ---- the sequence -------------------------------------------------------------------------------
    typedef enum logic [2:0] { Q_WAIT, Q_ID, Q_REG4, Q_REG1, Q_POLL, Q_STAT, Q_READ } qstate_t;
    qstate_t     q = Q_WAIT;
    logic        q_busy = 1'b0;                 // a transfer of this state was started
    logic [18:0] t = T_START;
    logic        cfg_pend = 1'b0;
    always_comb begin
        case (q)
            Q_ID:    tx_n = 16'h8F00;
            Q_REG4:  tx_n = {8'h23, 2'b10, fs, 4'b1000};
            Q_REG1:  tx_n = 16'h2097;
            Q_STAT:  tx_n = 16'hA700;                   // read STATUS_REG
            default: tx_n = 16'hE800;                   // read OUT_X_L and on, counting up
        endcase
    end

    always_ff @(posedge clk) begin
        go    <= 1'b0;
        new_v <= 1'b0;
        case (q)
            Q_WAIT, Q_POLL:
                if (t != 0) t <= t - 19'd1;
                else if (q == Q_WAIT) q <= Q_ID;
                else begin
                    q <= cfg_pend ? Q_REG4 : Q_STAT;
                    if (cfg_pend) cfg_pend <= 1'b0;
                end
            default:
                if (!q_busy && !busy) begin
                    go <= 1'b1;  q_busy <= 1'b1;
                    nb <= q == Q_READ ? 7'd56 : 7'd16;
                end else if (done) begin
                    q_busy <= 1'b0;
                    t <= T_POLL;
                    case (q)
                        Q_ID: begin
                            who <= rx[7:0];
                            present <= rx[7:0] == 8'h33;
                            if (rx[7:0] == 8'h33) q <= Q_REG4;
                            else begin q <= Q_WAIT;  t <= T_START; end
                        end
                        Q_REG4:  q <= Q_REG1;
                        Q_REG1:  begin q <= Q_POLL;  running <= 1'b1; end
                        Q_STAT:  q <= rx[3] ? Q_READ : Q_POLL;      // ZYXDA: a whole new reading
                        default: begin
                            q <= Q_POLL;
                            x <= {rx[39:32], rx[47:40]};
                            y <= {rx[23:16], rx[31:24]};
                            z <= {rx[7:0], rx[15:8]};
                            count <= count + 16'd1;
                            new_v <= 1'b1;
                        end
                    endcase
                end
        endcase
        if (cfg_we) begin fs <= cfg_fs;  cfg_pend <= 1'b1; end     // after the case: never lost
        if (rst) begin
            q <= Q_WAIT;  t <= T_START;  q_busy <= 1'b0;  cfg_pend <= 1'b0;  go <= 1'b0;
            present <= 1'b0;  running <= 1'b0;  count <= '0;  new_v <= 1'b0;  fs <= '0;
        end
    end
endmodule
