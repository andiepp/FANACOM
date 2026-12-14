// FANACOM - the entry board's top level (design 4.12): the MAX1000 (Trenz Electronic TEI0001, Intel
// MAX 10 10M08) with the serial engine ac_serial. There is no processor: this logic speaks the Arty
// firmware's serial protocol (design 5) on the board's USB serial port at 4 Mbaud (100 MHz / 25).
//
// A message, both ways:  0xA5, command, length (2 bytes), payload, CRC-16/CCITT-FALSE (2 bytes) over
// command, length and payload; little-endian. An answer has the command with bit 7 set and a status
// byte first (0 OK, 1 bad CRC, 2 unknown command, 3 bad length, 4 bad address). A request waits in a
// buffer of MAXP bytes and runs only when its CRC is right; a pause of 50 ms inside it starts over.
//
//   0x01 hello        -> "FANA", version, clock Hz, logic version (4 bytes each), capture samples (2),
//                        largest payload (2), board profile (1 byte: 1 = MAX1000)
//   0x02 write        n x (engine address 2, data 8)
//   0x03 read         n x (engine address 2)            -> n x data 8
//   0x04 read block   address 2, count 2                -> count x low word 4
//   0x05 reset engine
//   0x06 write block  address 2, then n x data 4
//   0x07 read ranges  n x (address 2, count 2)          -> the low words of every range
//   The stream and the startup patch (0x08 .. 0x0A) are not on this board: status 2.
//
// The outside world answers at engine addresses 0xF000..0xF0FF, as on the Arty:
//   0xF000 + n  input n (A0..A7)   write: [7:0] slot, [8] on, [31:16] zero code   read: [15:0] result, [31:16] count
//   0xF010 + k  pin k (D12, D13)   write: [7:0] a comparator's slot, [8] on        read: [8:0], [16] the pin
//   0xF020 + c  DAC c (D8..D11)    read: [15:0] the output code (0..65535 for -1.25..+1.25 MU)
//   0xF040      button USER        write: [7:0] slot, [8] on, [9] off value -1      read: [9:0], [16] pressed
//   0xF050 + j  LED j (LED0..7)    write: [7:0] the slot it shows, [8] on           read: [8:0], [31:16] code (8 bits, twice)
//   0xF060 + k  axis k (AX, AY, AZ) write: [7:0] slot, [8] on                        read: [15:0] reading, [31:16] count
//   0xF063      accelerometer      write: [1:0] full scale (+-2, 4, 8, 16 g)         read: [7:0] WHO_AM_I, [8] present,
//                                                                                     [9] running, [17:16] full scale
// An input's result is the ADC's 12 bits scaled to 16 (0..3.3 V at the pin = 0x0000..0xFFF0); with the
// zero code 0x8000 (1.65 V) the whole range is +-1 MU. An input that is on writes every result into its
// slot through the engine's queue: Q2.30 = (result - zero code) << 15. The DAC outputs follow the
// capture's channels A..D (first-order sigma-delta at 25 MHz, for an RC low-pass at the pin); a
// comparator pin shows whether that comparator's control was >= 0 in its last frame. An LED shows
// the last value written into its slot (dark at 0 MU and below, full at +1 MU); LED0..LED3 show IC, OP,
// HOLD and an overload while no slot is mapped to them, as an analog computer's lamps do. An axis of
// the accelerometer (max1000_accel.sv, design/max1000-accelerometer.md) that is on writes each new
// reading into its slot: Q2.30 = reading << 15, so the chip's full scale is +-1 MU. Logic version
// 1.1 (0x00010001): with the accelerometer.
`timescale 1ns / 1ps

module fanacom_max1000 #(
    parameter int BIT = 25,                     // clocks per bit: 4 Mbaud at 100 MHz
    parameter int REFRESH_BITS = 17,            // a tick every 2^17 clocks (1.3 ms): the button's slot is written again
    parameter int DEBOUNCE_TICKS = 8,           // 10 ms
    parameter int TIMEOUT_TICKS = 38,           // 50 ms
    parameter int MAXP = 2048,                  // largest payload, both ways
    parameter int ACCEL_START = 500000          // the accelerometer's boot: 5 ms
) (
    input  logic       CLK12M,
    input  logic       USER_BTN,                // low while pressed
    input  logic       UART_RXD,
    output logic       UART_TXD,
    output logic [7:0] LED,
    output logic [3:0] DAC,                     // sigma-delta outputs A..D
    output logic [1:0] CMP,                     // comparator pins
    output logic       SEN_CS,                  // the LIS3DH accelerometer (SPI)
    output logic       SEN_SPC,
    output logic       SEN_SDI,
    input  logic       SEN_SDO
);
    localparam logic [31:0] ID = 32'h46414E41, VERSION = 32'h00010000, LOGIC = 32'h00010001, CLK_HZ = 32'd100000000;
    localparam logic [7:0]  PROFILE = 8'd1;
    localparam logic [15:0] CAPTURE = 16'd1024, MAXPW = MAXP;
    localparam logic [7:0]  SOF = 8'hA5;
    localparam logic [7:0]  OK = 8'd0, BAD_CRC = 8'd1, UNKNOWN = 8'd2, BAD_LENGTH = 8'd3, BAD_ADDRESS = 8'd4;
    localparam logic [5:0]  TOUT = TIMEOUT_TICKS;
    localparam logic [3:0]  DTICKS = DEBOUNCE_TICKS;
    localparam logic [7:0]  RX_FIRST = BIT + BIT / 2 - 2, BIT_M1 = BIT - 1;    // (Quartus 18.1 has no N'() casts)

    // ---- clocks and resets: sys_rst for everything, rst also for the engine reset (command 0x05) ---
    logic clk, adc_clk, locked;
    max1000_pll pll (.clk12(CLK12M), .adc_clk(adc_clk), .clk(clk), .locked(locked));

    logic [7:0] por = 8'd0;
    logic       sys_rst = 1'b1, soft_rst = 1'b0, rst = 1'b1;
    always_ff @(posedge clk) begin
        if (!locked) por <= 8'd0;
        else if (por != 8'hFF) por <= por + 8'd1;
        sys_rst <= por != 8'hFF;
        rst <= sys_rst || soft_rst;
    end

    logic [REFRESH_BITS-1:0] kref = '0;
    logic tick = 1'b0;
    always_ff @(posedge clk) begin
        kref <= kref + 1'b1;
        tick <= kref == 0;
    end

    // ---- the engine ------------------------------------------------------------------------------
    logic        pw_valid = 1'b0;           // a write from the protocol
    logic [15:0] pw_addr;
    logic [63:0] pw_data;
    logic        iw_valid = 1'b0;           // from an input or the button, when the protocol has none
    logic [7:0]  iw_slot = '0;
    logic [31:0] iw_data = '0;
    logic        iw_key = 1'b0;                 // the write waiting is the button's or an axis's: kept
    logic        wr_valid, wr_ready;
    logic [15:0] wr_addr;
    logic [63:0] wr_data;
    assign wr_valid = pw_valid || iw_valid;
    assign wr_addr  = pw_valid ? pw_addr : {8'h00, iw_slot};
    assign wr_data  = pw_valid ? pw_data : {32'd0, iw_data};
    logic        rd_en = 1'b0, rd_valid;
    logic [15:0] rd_addr = '0;
    logic [63:0] rd_data;
    logic        idle, frame_done, ovl, chan_v, chan_op, cmp_v, cmp_dec, slot_we;
    logic [1:0]  mode;
    logic [127:0] chan;
    logic [7:0]  cmp_slot, slot_addr;
    logic [31:0] slot_val;

    ac_serial engine (
        .clk(clk), .rst(rst),
        .wr_valid(wr_valid), .wr_ready(wr_ready), .wr_addr(wr_addr), .wr_data(wr_data),
        .rd_en(rd_en), .rd_addr(rd_addr), .rd_valid(rd_valid), .rd_data(rd_data),
        .idle(idle), .frame_done(frame_done), .mode_o(mode), .ovl_o(ovl),
        .chan_o(chan), .chan_v_o(chan_v), .chan_op_o(chan_op),
        .cmp_v_o(cmp_v), .cmp_slot_o(cmp_slot), .cmp_dec_o(cmp_dec),
        .slot_we_o(slot_we), .slot_addr_o(slot_addr), .slot_val_o(slot_val));

    // ---- the serial port: 8N1 -----------------------------------------------------------------------
    logic [2:0] rxs = 3'b111;
    logic       rx_v = 1'b0, rx_busy = 1'b0;
    logic [7:0] rx_b = '0, rx_sh = '0, rx_cnt = '0;
    logic [3:0] rx_bit = '0;
    always_ff @(posedge clk) begin
        rxs  <= {rxs[1:0], UART_RXD};
        rx_v <= 1'b0;
        if (!rx_busy) begin
            if (!rxs[2]) begin                            // a start bit: sample each bit in its middle
                rx_busy <= 1'b1;  rx_cnt <= RX_FIRST;  rx_bit <= '0;
            end
        end else if (rx_cnt != 0)
            rx_cnt <= rx_cnt - 8'd1;
        else begin
            rx_cnt <= BIT_M1;
            if (rx_bit == 4'd8) begin                     // the stop bit
                rx_busy <= 1'b0;
                rx_v <= rxs[2];
                rx_b <= rx_sh;
            end else begin
                rx_sh  <= {rxs[2], rx_sh[7:1]};
                rx_bit <= rx_bit + 4'd1;
            end
        end
        if (sys_rst) begin rx_busy <= 1'b0;  rx_v <= 1'b0; end
    end

    logic       tx_go = 1'b0, tx_busy = 1'b0;
    logic [7:0] tx_b = '0, tx_cnt = '0;
    logic [9:0] tx_sh = 10'h3FF;
    logic [3:0] tx_n = '0;
    assign UART_TXD = tx_sh[0];
    always_ff @(posedge clk) begin
        if (!tx_busy) begin
            if (tx_go) begin
                tx_sh <= {1'b1, tx_b, 1'b0};  tx_busy <= 1'b1;  tx_cnt <= BIT_M1;  tx_n <= '0;
            end
        end else if (tx_cnt != 0)
            tx_cnt <= tx_cnt - 8'd1;
        else begin
            tx_cnt <= BIT_M1;
            tx_sh  <= {1'b1, tx_sh[9:1]};
            tx_n   <= tx_n + 4'd1;
            if (tx_n == 4'd9) tx_busy <= 1'b0;
        end
        if (sys_rst) begin tx_busy <= 1'b0;  tx_sh <= 10'h3FF; end
    end

    function automatic logic [15:0] crc_upd(input logic [15:0] c, input logic [7:0] d);
        logic [15:0] x;
        x = c ^ {d, 8'h00};
        for (int i = 0; i < 8; i++)
            x = x[15] ? ({x[14:0], 1'b0} ^ 16'h1021) : {x[14:0], 1'b0};
        return x;
    endfunction

    // ---- receiving a request into the buffer ---------------------------------------------------------
    (* ramstyle = "no_rw_check" *) logic [7:0] rbuf [0:MAXP-1];
    logic        rb_we = 1'b0;
    logic [10:0] rb_wa = '0;
    logic [7:0]  rb_wd = '0;
    logic [10:0] ba = '0;                         // the executor's read address
    logic [7:0]  bq;
    always_ff @(posedge clk) begin
        if (rb_we) rbuf[rb_wa] <= rb_wd;
        bq <= rbuf[ba];
    end

    typedef enum logic [2:0] { R_SOF, R_CMD, R_L0, R_L1, R_PAY, R_C0, R_C1, R_BUSY } rstate_t;
    rstate_t     rs = R_SOF;
    logic [7:0]  m_cmd = '0, m_crc0 = '0;
    logic [15:0] m_len = '0, m_cnt = '0, m_crc = '0;
    logic [5:0]  r_idle = '0;                     // ticks since the last byte
    logic        ex_start = 1'b0, ex_done;
    logic [7:0]  ex_err = '0;                      // OK: run it; else the status to answer
    always_ff @(posedge clk) begin
        rb_we    <= 1'b0;
        ex_start <= 1'b0;
        if (rx_v) r_idle <= '0;
        else if (tick && r_idle != TOUT) r_idle <= r_idle + 6'd1;
        if (rs != R_SOF && rs != R_BUSY && r_idle == TOUT) rs <= R_SOF;
        if (rx_v)
            case (rs)
                R_SOF: if (rx_b == SOF) rs <= R_CMD;
                R_CMD: begin m_cmd <= rx_b;  m_crc <= crc_upd(16'hFFFF, rx_b);  rs <= R_L0; end
                R_L0:  begin m_len[7:0] <= rx_b;  m_crc <= crc_upd(m_crc, rx_b);  rs <= R_L1; end
                R_L1: begin
                    m_len[15:8] <= rx_b;  m_crc <= crc_upd(m_crc, rx_b);  m_cnt <= '0;
                    if ({rx_b, m_len[7:0]} > MAXPW) begin
                        ex_err <= BAD_LENGTH;  ex_start <= 1'b1;  rs <= R_BUSY;
                    end else
                        rs <= {rx_b, m_len[7:0]} == 16'd0 ? R_C0 : R_PAY;
                end
                R_PAY: begin
                    rb_we <= 1'b1;  rb_wa <= m_cnt[10:0];  rb_wd <= rx_b;
                    m_crc <= crc_upd(m_crc, rx_b);
                    m_cnt <= m_cnt + 16'd1;
                    if (m_cnt + 16'd1 == m_len) rs <= R_C0;
                end
                R_C0: begin m_crc0 <= rx_b;  rs <= R_C1; end
                R_C1: begin
                    ex_err   <= {rx_b, m_crc0} == m_crc ? OK : BAD_CRC;
                    ex_start <= 1'b1;
                    rs <= R_BUSY;
                end
                default: ;                                // R_BUSY: bytes now are dropped
            endcase
        if (rs == R_BUSY && ex_done) rs <= R_SOF;
        if (sys_rst) rs <= R_SOF;
    end

    // ---- the outside world's registers ---------------------------------------------------------------
    logic [7:0]  in_on = '0;                   // the inputs' maps and results are in RAM (below)
    logic [31:0] in_res_h;                     // the result and count of input ra[2:0], a clock late
    logic [7:0]  pin_slot [0:1];
    logic [1:0]  pin_on = '0;
    logic [15:0] dac_code [0:3];
    logic [7:0]  key_slot = '0;
    logic        key_on = 1'b0, key_neg = 1'b0, key_state = 1'b0;
    logic [7:0]  led_slot [0:7];
    logic [7:0]  led_on = '0;
    logic [7:0]  led_code [0:7];
    logic [7:0]  acc_slot [0:2];
    logic [2:0]  acc_on = '0;
    // the accelerometer's outputs (the unit is below)
    logic        a_new, a_present, a_run;
    logic [15:0] a_val [0:2];
    logic [15:0] a_count;
    logic [7:0]  a_who;
    logic [1:0]  a_fs;
    logic        io_we = 1'b0;              // a write of io_d to io_a (the executor's address and data)
    logic [7:0]  io_a;
    logic [31:0] io_d;

    always_ff @(posedge clk) begin
        if (io_we && io_a[7:3] == 5'b00000) begin
            in_on[io_a[2:0]] <= io_d[8];
        end
        if (io_we && io_a[7:1] == 7'b0001000) begin
            pin_slot[io_a[0]] <= io_d[7:0];  pin_on[io_a[0]] <= io_d[8];
        end
        if (io_we && io_a == 8'h40) begin
            key_slot <= io_d[7:0];  key_on <= io_d[8];  key_neg <= io_d[9];
        end
        if (io_we && io_a[7:3] == 5'b01010) begin
            led_slot[io_a[2:0]] <= io_d[7:0];  led_on[io_a[2:0]] <= io_d[8];
        end
        if (io_we && io_a[7:2] == 6'b011000 && io_a[1:0] != 2'd3) begin
            acc_slot[io_a[1:0]] <= io_d[7:0];  acc_on[io_a[1:0]] <= io_d[8];
        end
        if (rst) begin
            in_on <= '0;  pin_on <= '0;  key_on <= 1'b0;  key_neg <= 1'b0;  key_slot <= '0;  led_on <= '0;  acc_on <= '0;
            for (int i = 0; i < 8; i++) begin
                led_slot[i] <= '0;
            end
            pin_slot[0] <= '0;  pin_slot[1] <= '0;
        end
    end

    logic [31:0] io_r;
    logic [7:0]  ra;
    always_comb begin
        io_r = 32'd0;
        if (ra[7:3] == 5'b00000)       io_r = in_res_h;
        else if (ra[7:1] == 7'b0001000) io_r = {15'd0, CMP[ra[0]], 7'd0, pin_on[ra[0]], pin_slot[ra[0]]};
        else if (ra[7:2] == 6'b001000)  io_r = {16'd0, dac_code[ra[1:0]]};
        else if (ra == 8'h40)           io_r = {15'd0, key_state, 6'd0, key_neg, key_on, key_slot};
        else if (ra[7:3] == 5'b01010)   io_r = {led_code[ra[2:0]], led_code[ra[2:0]], 7'd0, led_on[ra[2:0]], led_slot[ra[2:0]]};
        else if (ra == 8'h63)           io_r = {14'd0, a_fs, 6'd0, a_run, a_present, a_who};
        else if (ra[7:2] == 6'b011000)  io_r = {a_count, a_val[ra[1:0]]};
    end

    // ---- running a request and answering it ---------------------------------------------------------
    // Subroutines with a return state: X_FETCH (fn bytes of the request into fld), X_SEND (sn bytes of
    // sdat out, into the CRC when s_crc), X_WR (w_addr, w_data), X_RD (w_addr into sdat). The address
    // and data come from the bytes fetched, in a block (blk) the address from a_cur.
    typedef enum logic [5:0] {
        X_IDLE, X_START, X_MOD10, X_RESET, X_HDR0, X_HDR1, X_CRC, X_END,
        X_FETCH, X_FETCH2, X_SEND, X_WR, X_WR2, X_RD, X_RD_IO, X_RD2, X_HELLO,
        X_W_NEXT, X_W_DO, X_WB_A, X_WB_NEXT, X_WB_DO,
        X_R_NEXT, X_R_DO, X_R_SEND, X_B_HEAD, X_B_NEXT, X_B_SEND,
        X_RR_P1, X_RR_P1F, X_RR_CHK, X_RR_ENT, X_RR_ENTF
    } xstate_t;
    xstate_t     xs = X_IDLE, x_ret = X_IDLE, x_body = X_CRC, x_range = X_CRC;
    logic [79:0] fld = '0;
    logic [3:0]  fi = '0, fn = '0, si = '0, sn = '0;
    logic [63:0] sdat = '0;
    logic        s_crc = 1'b0;
    logic [15:0] crc = '0;
    logic [7:0]  status = '0;
    logic [15:0] alen = '0;                        // the answer's length, the status included
    logic [15:0] n_left = '0, a_cur = '0, c_left = '0, mod = '0;
    logic [25:0] total = '0;
    logic        bad_addr = 1'b0;
    logic        blk = 1'b0;
    logic [15:0] w_addr;
    logic [63:0] w_data;
    logic [1:0]  hpart = '0;
    logic [4:0]  rst_hold = '0;
    assign w_addr  = blk ? a_cur : fld[15:0];
    assign w_data  = blk ? {32'd0, fld[31:0]} : fld[79:16];
    assign pw_addr = w_addr;                       // held while pw_valid: nothing is fetched meanwhile
    assign pw_data = w_data;
    assign io_a    = w_addr[7:0];
    assign io_d    = w_data[31:0];
    assign ra      = w_addr[7:0];

    always_ff @(posedge clk) begin
        tx_go   <= 1'b0;
        rd_en   <= 1'b0;
        io_we   <= 1'b0;
        ex_done <= 1'b0;
        if (pw_valid && wr_ready) pw_valid <= 1'b0;
        soft_rst <= rst_hold != 0;
        if (rst_hold != 0) rst_hold <= rst_hold - 5'd1;

        case (xs)
            X_IDLE:
                if (ex_start) begin
                    ba <= '0;  status <= ex_err;  alen <= 16'd1;  x_body <= X_CRC;  blk <= m_cmd == 8'h04 || m_cmd == 8'h06 || m_cmd == 8'h07;
                    xs <= ex_err != OK ? X_HDR0 : X_START;
                end
            X_START:
                case (m_cmd)
                    8'h01: begin alen <= 16'd22;  hpart <= '0;  x_body <= X_HELLO;  xs <= X_HDR0; end
                    8'h02: begin mod <= m_len;  xs <= X_MOD10; end
                    8'h03:
                        if (m_len[0] || {2'b00, m_len, 2'b00} + 20'd1 > MAXP) begin status <= BAD_LENGTH;  xs <= X_HDR0; end
                        else begin
                            alen <= {m_len[13:0], 2'b00} + 16'd1;  n_left <= {1'b0, m_len[15:1]};
                            x_body <= X_R_NEXT;  xs <= X_HDR0;
                        end
                    8'h04:
                        if (m_len != 16'd4) begin status <= BAD_LENGTH;  xs <= X_HDR0; end
                        else begin fn <= 4'd4;  fi <= '0;  x_ret <= X_B_HEAD;  xs <= X_FETCH; end
                    8'h05: begin rst_hold <= 5'd16;  xs <= X_RESET; end
                    8'h06:
                        if (m_len[1:0] != 2'd2) begin status <= BAD_LENGTH;  xs <= X_HDR0; end
                        else begin fn <= 4'd2;  fi <= '0;  x_ret <= X_WB_A;  xs <= X_FETCH; end
                    8'h07:
                        if (m_len[1:0] != 2'd0) begin status <= BAD_LENGTH;  xs <= X_HDR0; end
                        else begin n_left <= {2'b00, m_len[15:2]};  total <= '0;  bad_addr <= 1'b0;  xs <= X_RR_P1; end
                    default: begin status <= UNKNOWN;  xs <= X_HDR0; end
                endcase

            X_MOD10:                                        // a write list is a multiple of 10 bytes
                if (mod >= 16'd10) mod <= mod - 16'd10;
                else if (mod != 0) begin status <= BAD_LENGTH;  xs <= X_HDR0; end
                else begin n_left <= m_len;  xs <= X_W_NEXT; end
            X_RESET:                                        // the engine and the outside world
                if (rst_hold == 0 && !soft_rst && !rst) xs <= X_HDR0;

            // the answer's head: SOF (outside the CRC), then command, length and status
            X_HDR0: begin
                crc  <= 16'hFFFF;
                sdat <= {56'd0, SOF};  sn <= 4'd1;  si <= '0;  s_crc <= 1'b0;  x_ret <= X_HDR1;  xs <= X_SEND;
            end
            X_HDR1: begin
                sdat <= {32'd0, status, alen[15:8], alen[7:0], m_cmd | 8'h80};
                sn <= 4'd4;  si <= '0;  s_crc <= 1'b1;
                x_ret <= status == OK ? x_body : X_CRC;
                xs <= X_SEND;
            end
            X_CRC: begin
                sdat <= {48'd0, crc[15:8], crc[7:0]};  sn <= 4'd2;  si <= '0;  s_crc <= 1'b0;  x_ret <= X_END;  xs <= X_SEND;
            end
            X_END: begin
                ex_done <= 1'b1;
                xs <= X_IDLE;
            end

            // the subroutines
            X_FETCH: xs <= X_FETCH2;                         // bq holds the byte at ba a clock later
            X_FETCH2: begin
                fld[fi * 8 +: 8] <= bq;
                fi <= fi + 4'd1;
                ba <= ba + 11'd1;
                xs <= fi + 4'd1 == fn ? x_ret : X_FETCH;
            end
            X_SEND:
                if (!tx_busy && !tx_go) begin
                    tx_go <= 1'b1;
                    tx_b  <= sdat[si * 8 +: 8];
                    if (s_crc) crc <= crc_upd(crc, sdat[si * 8 +: 8]);
                    si <= si + 4'd1;
                    if (si + 4'd1 == sn) xs <= x_ret;
                end
            X_WR:
                if (w_addr[15:8] == 8'hF0) begin
                    io_we <= 1'b1;  xs <= x_ret;
                end else begin
                    pw_valid <= 1'b1;  xs <= X_WR2;
                end
            X_WR2: if (!pw_valid) xs <= x_ret;               // the engine took it
            X_RD:
                if (w_addr[15:8] == 8'hF0)
                    xs <= X_RD_IO;                          // in_res_h is a clock late
                else begin
                    rd_en <= 1'b1;  rd_addr <= w_addr;  xs <= X_RD2;
                end
            X_RD_IO: begin sdat <= {32'd0, io_r};  xs <= x_ret; end
            X_RD2: if (rd_valid) begin sdat <= rd_data;  xs <= x_ret; end

            // 0x01 hello
            X_HELLO: begin
                hpart <= hpart + 2'd1;
                si <= '0;  s_crc <= 1'b1;  xs <= X_SEND;
                case (hpart)
                    2'd0:    begin sdat <= {VERSION, ID};  sn <= 4'd8;  x_ret <= X_HELLO; end
                    2'd1:    begin sdat <= {LOGIC, CLK_HZ};  sn <= 4'd8;  x_ret <= X_HELLO; end
                    default: begin sdat <= {24'd0, PROFILE, MAXPW, CAPTURE};  sn <= 4'd5;  x_ret <= X_CRC; end
                endcase
            end

            // 0x02 write: records of address 2, data 8 (n_left counts bytes); answered when all are in
            X_W_NEXT:
                if (n_left == 0) xs <= X_HDR0;
                else begin fn <= 4'd10;  fi <= '0;  x_ret <= X_W_DO;  xs <= X_FETCH; end
            X_W_DO: begin
                n_left <= n_left - 16'd10;  x_ret <= X_W_NEXT;  xs <= X_WR;
            end

            // 0x06 write block: address 2, then words of 4
            X_WB_A: begin
                a_cur  <= fld[15:0] - 16'd1;                    // counted up before each word
                n_left <= {2'b00, m_len[15:2]};
                if ({1'b0, fld[15:0]} + {3'b000, m_len[15:2]} > 17'h10000) begin status <= BAD_ADDRESS;  xs <= X_HDR0; end
                else xs <= X_WB_NEXT;
            end
            X_WB_NEXT:
                if (n_left == 0) xs <= X_HDR0;
                else begin fn <= 4'd4;  fi <= '0;  x_ret <= X_WB_DO;  xs <= X_FETCH; end
            X_WB_DO: begin
                a_cur <= a_cur + 16'd1;  n_left <= n_left - 16'd1;  x_ret <= X_WB_NEXT;  xs <= X_WR;
            end

            // 0x03 read: addresses of 2, answers of 8
            X_R_NEXT:
                if (n_left == 0) xs <= X_CRC;
                else begin fn <= 4'd2;  fi <= '0;  x_ret <= X_R_DO;  xs <= X_FETCH; end
            X_R_DO: begin n_left <= n_left - 16'd1;  x_ret <= X_R_SEND;  xs <= X_RD; end
            X_R_SEND: begin
                sn <= 4'd8;  si <= '0;  s_crc <= 1'b1;  x_ret <= X_R_NEXT;  xs <= X_SEND;
            end

            // 0x04 read block: address 2, count 2; then words of 4
            X_B_HEAD: begin
                a_cur <= fld[15:0] - 16'd1;  c_left <= fld[31:16];  x_range <= X_CRC;
                if ({2'b00, fld[31:16], 2'b00} + 20'd1 > MAXP) begin status <= BAD_LENGTH;  xs <= X_HDR0; end
                else if ({1'b0, fld[15:0]} + {1'b0, fld[31:16]} > 17'h10000) begin status <= BAD_ADDRESS;  xs <= X_HDR0; end
                else begin alen <= {fld[29:16], 2'b00} + 16'd1;  x_body <= X_B_NEXT;  xs <= X_HDR0; end
            end
            X_B_NEXT:                                       // the words of a range; then x_range
                if (c_left == 0) xs <= x_range;
                else begin
                    a_cur <= a_cur + 16'd1;  c_left <= c_left - 16'd1;  x_ret <= X_B_SEND;  xs <= X_RD;
                end
            X_B_SEND: begin
                sn <= 4'd4;  si <= '0;  s_crc <= 1'b1;  x_ret <= X_B_NEXT;  xs <= X_SEND;
            end

            // 0x07 read ranges: a first pass checks the ranges and counts the words, the second answers
            X_RR_P1:
                if (n_left == 0) xs <= X_RR_CHK;
                else begin fn <= 4'd4;  fi <= '0;  x_ret <= X_RR_P1F;  xs <= X_FETCH; end
            X_RR_P1F: begin
                total <= total + {10'd0, fld[31:16]};
                if ({1'b0, fld[15:0]} + {1'b0, fld[31:16]} > 17'h10000) bad_addr <= 1'b1;
                n_left <= n_left - 16'd1;
                xs <= X_RR_P1;
            end
            X_RR_CHK: begin
                ba <= '0;  n_left <= {2'b00, m_len[15:2]};  x_range <= X_RR_ENT;
                if (bad_addr) begin status <= BAD_ADDRESS;  xs <= X_HDR0; end
                else if ({total, 2'b00} + 28'd1 > MAXP) begin status <= BAD_LENGTH;  xs <= X_HDR0; end
                else begin alen <= {total[13:0], 2'b00} + 16'd1;  x_body <= X_RR_ENT;  xs <= X_HDR0; end
            end
            X_RR_ENT:
                if (n_left == 0) xs <= X_CRC;
                else begin fn <= 4'd4;  fi <= '0;  x_ret <= X_RR_ENTF;  xs <= X_FETCH; end
            X_RR_ENTF: begin
                a_cur <= fld[15:0] - 16'd1;  c_left <= fld[31:16];  n_left <= n_left - 16'd1;  xs <= X_B_NEXT;
            end
            default: xs <= X_IDLE;
        endcase

        if (sys_rst) begin
            xs <= X_IDLE;  pw_valid <= 1'b0;  rst_hold <= '0;  soft_rst <= 1'b0;
        end
    end

    // ---- the button: synchronised, debounced (DEBOUNCE_TICKS ticks), written into its slot ----------
    // It is written at every tick, so also right after it changes, and when its map is written.
    logic [1:0]  ks = 2'b00;
    logic [3:0]  kcnt = '0;                       // ticks the pin has differed from key_state
    logic        key_pend = 1'b0, key_ack = 1'b0;
    always_ff @(posedge clk) begin
        ks <= {ks[0], !USER_BTN};
        if (ks[1] == key_state) kcnt <= '0;
        else if (tick) begin
            if (kcnt == DTICKS - 4'd1) begin
                kcnt <= '0;
                key_state <= ks[1];
            end else
                kcnt <= kcnt + 4'd1;
        end
        if (tick || (io_we && io_a == 8'h40)) key_pend <= 1'b1;
        else if (key_ack) key_pend <= 1'b0;
        if (rst) begin key_pend <= 1'b0;  key_state <= 1'b0;  kcnt <= '0; end
    end

    // ---- the analog inputs: ADC results into value slots -------------------------------------------
    logic        s_valid;
    logic [2:0]  s_input;
    logic [15:0] s_raw;
    max1000_adc adc (.clk(clk), .rst(sys_rst), .adc_clk(adc_clk), .locked(locked),
                     .s_valid(s_valid), .s_input(s_input), .s_raw(s_raw));

    // the inputs' maps {zero code, slot} and results {count, result} in RAM; results come at least a
    // microsecond apart, so a result's count is read in one clock and written in the next
    (* ramstyle = "M9K, no_rw_check" *) logic [23:0] map_ram [0:7];
    (* ramstyle = "M9K, no_rw_check" *) logic [31:0] res_ram [0:7];
    logic [23:0] map_q;
    logic [31:0] res_q;
    logic        q0_v = 1'b0;
    logic [2:0]  q0_in = '0;
    logic [15:0] q0_raw = '0;
    logic [3:0]  clr = 4'd8;                      // after a reset the results are cleared, one a clock (8: done)
    logic [2:0]  res_a;
    logic        res_we;
    logic [31:0] res_d;
    assign res_a  = !clr[3] ? clr[2:0] : q0_v ? q0_in : s_input;
    assign res_we = !clr[3] || q0_v;
    assign res_d  = !clr[3] ? 32'd0 : {res_q[31:16] + 16'd1, q0_raw};
    always_ff @(posedge clk) begin
        if (io_we && io_a[7:3] == 5'b00000) map_ram[io_a[2:0]] <= {io_d[31:16], io_d[7:0]};
        map_q <= map_ram[s_input];
    end
    always_ff @(posedge clk) begin
        if (res_we) res_ram[res_a] <= res_d;
        res_q <= res_ram[res_a];
    end
    always_ff @(posedge clk)
        in_res_h <= res_ram[ra[2:0]];

    logic [2:0]         acc_pend = '0, acc_ack = '0;   // axes with a new reading to write
    logic [1:0]         acc_k;
    assign acc_k = acc_pend[0] ? 2'd0 : acc_pend[1] ? 2'd1 : 2'd2;
    always_ff @(posedge clk) begin
        acc_pend <= (acc_pend & ~acc_ack) | (a_new ? acc_on : 3'd0);
        if (rst) acc_pend <= '0;
    end
    logic               p1_v = 1'b0, p2_v = 1'b0;
    logic [7:0]         p1_slot = '0, p2_slot = '0;
    logic signed [17:0] p1_d = '0;
    logic signed [16:0] p2_c = '0;
    always_ff @(posedge clk) begin
        q0_v   <= s_valid;                          // map_q and res_q are input q0_in's a clock later
        q0_in  <= s_input;
        q0_raw <= s_raw;
        if (!clr[3]) clr <= clr + 4'd1;
        p1_v    <= q0_v && clr[3] && in_on[q0_in];
        p1_slot <= map_q[7:0];
        p1_d    <= $signed({2'b00, q0_raw}) - $signed({2'b00, map_q[23:8]});
        p2_v    <= p1_v;
        p2_slot <= p1_slot;
        p2_c    <= (p1_d > 18'sd40960) ? 17'sd40960 : (p1_d < -18'sd40960) ? -17'sd40960 : p1_d[16:0];
        key_ack <= 1'b0;
        acc_ack <= 3'd0;
        if (p2_v && !(iw_valid && iw_key)) begin         // the latest result wins a write still waiting
            iw_valid <= 1'b1;  iw_key <= 1'b0;  iw_slot <= p2_slot;  iw_data <= {p2_c[16:0], 15'd0};
        end else if (iw_valid && !pw_valid && wr_ready)
            iw_valid <= 1'b0;
        else if (!iw_valid && key_pend && key_on && !key_ack) begin
            iw_valid <= 1'b1;  iw_key <= 1'b1;  iw_slot <= key_slot;
            iw_data  <= key_state ? 32'h40000000 : key_neg ? 32'hC0000000 : 32'd0;
            key_ack  <= 1'b1;
        end else if (!iw_valid && acc_pend != 3'd0) begin
            iw_valid <= 1'b1;  iw_key <= 1'b1;
            iw_slot  <= acc_slot[acc_k];
            iw_data  <= {a_val[acc_k][15], a_val[acc_k], 15'd0};
            acc_ack[acc_k] <= 1'b1;
        end
        if (rst) begin
            q0_v <= 1'b0;  p1_v <= 1'b0;  p2_v <= 1'b0;  iw_valid <= 1'b0;  iw_key <= 1'b0;  key_ack <= 1'b0;
            clr <= '0;
        end
    end

    // ---- the accelerometer: each new reading of an axis that is on into its slot ---------------------
    max1000_accel #(.START_CLOCKS(ACCEL_START)) accel (
        .clk(clk), .rst(sys_rst), .cfg_we(io_we && io_a == 8'h63), .cfg_fs(io_d[1:0]),
        .cs(SEN_CS), .spc(SEN_SPC), .sdi(SEN_SDI), .sdo(SEN_SDO),
        .new_v(a_new), .x(a_val[0]), .y(a_val[1]), .z(a_val[2]), .count(a_count),
        .who(a_who), .present(a_present), .running(a_run), .fs(a_fs));

    // ---- DAC outputs: channel value x 0.80078 (-1.25..+1.25 MU -> 1..65535), first-order sigma-delta
    // The Arty's shift-adds, bit for bit, for one channel a clock: each channel moves at 25 MHz.
    logic [1:0]         dc0 = '0, dc1 = '0, dc2 = '0, dc3 = '0;
    logic signed [31:0] dx = '0;
    logic signed [33:0] da = '0, db = '0, dd = '0, ds = '0;
    logic signed [18:0] dq;
    logic [15:0]        acc [0:3];
    assign dq = ds[33:15];
    always_ff @(posedge clk) begin
        dc0 <= dc0 + 2'd1;
        // 0.8 ~ 1 - 1/4 + 1/16 - 1/64 + 1/256 = 0.80078
        dx <= $signed(chan[32 * dc0 +: 32]);                          dc1 <= dc0;
        da <= dx - (dx >>> 2);  db <= (dx >>> 4) - (dx >>> 6);  dd <= dx >>> 8;  dc2 <= dc1;
        ds <= da + db + dd;                                           dc3 <= dc2;
        dac_code[dc3] <= dq > 19'sd32767 ? 16'hFFFF : dq < -19'sd32767 ? 16'h0001 : dq[15:0] + 16'h8000;
        {DAC[dc3], acc[dc3]} <= {1'b0, acc[dc3]} + {1'b0, dac_code[dc3]};
        if (rst) begin
            DAC <= '0;
            for (int c = 0; c < 4; c++) acc[c] <= '0;
        end
    end

    // ---- LEDs: each keeps its slot's last value (8 bits) and shines with it; else the lamps ----------
    // One LED a clock through one first-order sigma-delta (12.5 MHz each).
    logic        l_we = 1'b0;
    logic [7:0]  l_addr = '0;
    logic [31:0] l_val = '0;
    logic [7:0]  lacc [0:7];
    logic [7:0]  l_pwm = '0;
    logic [2:0]  lc = '0;
    logic [3:0]  lamp = '0;
    always_ff @(posedge clk) begin
        l_we <= slot_we;  l_addr <= slot_addr;  l_val <= slot_val;
        lamp <= {ovl, mode == 2'd2, mode == 2'd1, mode == 2'd0};
        for (int m = 0; m < 8; m++) begin
            if (l_we && led_on[m] && l_addr == led_slot[m])       // Q2.30: dark below 0, full from +1 MU
                led_code[m] <= l_val[31] ? 8'd0 : l_val[30] ? 8'hFF : l_val[29:22];
            if (io_we && io_a == 8'h50 + m)
                led_code[m] <= 8'd0;
            LED[m] <= led_on[m] ? l_pwm[m] : m < 4 ? lamp[m] : 1'b0;
        end
        lc <= lc + 3'd1;
        {l_pwm[lc], lacc[lc]} <= {1'b0, lacc[lc]} + {1'b0, led_code[lc]};
        if (rst) begin
            l_pwm <= '0;
            for (int m = 0; m < 8; m++) begin lacc[m] <= '0;  led_code[m] <= '0; end
        end
    end

    // ---- comparator pins ------------------------------------------------------------------------
    logic       k_v = 1'b0, k_dec = 1'b0;
    logic [7:0] k_slot = '0;
    always_ff @(posedge clk) begin
        k_v <= cmp_v;  k_slot <= cmp_slot;  k_dec <= cmp_dec;
        for (int k = 0; k < 2; k++)
            if (k_v && pin_on[k] && k_slot == pin_slot[k])
                CMP[k] <= k_dec;
        if (rst) CMP <= '0;
    end
endmodule
