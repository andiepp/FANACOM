// FANACOM - the engine as an AXI4-Lite slave for the Zynq (design 4.9), with the outside world
// (design 4.10): analog inputs from the XADC, sigma-delta outputs and comparator pins.
//
// The engine's 64-bit registers sit at byte address 8 x (engine address): the low word at +0, the high
// word at +4. Writing the high word sends both words to the engine; reading the low word reads the
// engine and keeps the high word for a following read at +4. Engine addresses that take 32 bits or
// fewer still need the high-word write (0 is fine) to happen. From byte address 0x80000 on, the
// wrapper's own registers:
//
//   0x80000  read: 0x46414E41 ("FANA")       0x80004  read: wrapper version
//   0x80008  read: engine clock in Hz        0x8000C  write 1: reset the engine
//
// The outside world answers at engine addresses 0xF000..0xF0FF (they never reach the engine, so the
// serial protocol reaches them as it reaches the engine):
//
//   0xF000 + n  input n (A0..A8)    write: [7:0] value slot, [8] on, [31:16] zero code (0x8000: mid-range)
//                                   read:  [15:0] last result, [31:16] results so far
//   0xF010 + k  pin k (IO4..IO7)    write: [7:0] a comparator's output slot, [8] on
//                                   read:  [8:0] as written, [16] the pin
//   0xF020 + c  DAC c (IO0..IO3)    read:  [15:0] the output code (0..65535 for -1.25..+1.25 MU)
//   0xF030      stream              write: decimation (OP frames per sample, 0: off), empties the FIFO
//                                   read:  [12:0] samples in the FIFO, [31:16] samples lost (FIFO full)
//   0xF031      stream sample       read:  low word A [15:0], B [31:16] (takes the sample out of the FIFO),
//                                          then high word C, D
//   0xF040 + k  switch/button k     write: [7:0] value slot, [8] on, [9] off value -1 (else 0)
//               (SW0, SW1, BTN0..3) read:  [9:0] as written, [16] the pin (debounced)
//   0xF050 + j  LED colour j        write: [7:0] the value slot it shows, [8] on
//               (LD4 r g b, LD5)    read:  [8:0] as written, [31:16] its code (0..65535 for 0..1 MU)
//
// An input that is on writes every result into its value slot through the engine's queue, so it lands
// between two frames: Q2.30 = clamp(result - zero code, +-40960) << 15, that is +-1 MU for the whole
// range (A0..A5: 0..3.3 V at the pin, 1.65 V = 0). The DAC outputs follow the capture's channels A..D,
// read after every frame, in any mode: first-order sigma-delta at 25 MHz, for an RC low-pass at the pin.
// A comparator pin shows whether that comparator's control was >= 0 in its last frame. The board's
// switches and buttons (design 6.11), debounced, write +1 MU (on, pressed) or their off value into their
// slots through the queue, as the inputs do: when they change, when their map is written and every 1.3 ms.
// An LED colour keeps the last value written into its slot (results and host writes alike) and shines
// with it, dark at 0 MU and below, full at +1 MU, through a sigma-delta at a quarter of the full current.
// The stream takes
// the same four channels after every decimation-th OP frame, 16 bits each (value >> 16), into a FIFO of
// 2,048 samples that the ARM empties.
//
// LD0..LD3 show the mode of the last frame (IC, OP, HOLD) and an overload, as an analog computer's
// lamps do. One clock for the AXI side and the engine: the block design puts a clock converter in
// front of it.
`timescale 1ns / 1ps

module fanacom_top #(
    parameter integer CLK_HZ = 200000000,
    parameter integer DEBOUNCE = 2000000,   // clocks a switch or button must hold still: 10 ms
    parameter integer REFRESH_BITS = 18     // the switches and buttons are written again every 2^18 clocks
) (
    (* X_INTERFACE_INFO = "xilinx.com:signal:clock:1.0 s_axi_aclk CLK" *)
    (* X_INTERFACE_PARAMETER = "ASSOCIATED_BUSIF s_axi, ASSOCIATED_RESET s_axi_aresetn" *)
    input  wire        s_axi_aclk,
    (* X_INTERFACE_INFO = "xilinx.com:signal:reset:1.0 s_axi_aresetn RST" *)
    (* X_INTERFACE_PARAMETER = "POLARITY ACTIVE_LOW" *)
    input  wire        s_axi_aresetn,
    input  wire [19:0] s_axi_awaddr,
    input  wire [2:0]  s_axi_awprot,
    input  wire        s_axi_awvalid,
    output reg         s_axi_awready,
    input  wire [31:0] s_axi_wdata,
    input  wire [3:0]  s_axi_wstrb,
    input  wire        s_axi_wvalid,
    output reg         s_axi_wready,
    output wire [1:0]  s_axi_bresp,
    output reg         s_axi_bvalid,
    input  wire        s_axi_bready,
    input  wire [19:0] s_axi_araddr,
    input  wire [2:0]  s_axi_arprot,
    input  wire        s_axi_arvalid,
    output reg         s_axi_arready,
    output reg  [31:0] s_axi_rdata,
    output wire [1:0]  s_axi_rresp,
    output reg         s_axi_rvalid,
    input  wire        s_axi_rready,
    output reg  [3:0]  led,
    input  wire [8:0]  an_p,             // XADC inputs A0..A8
    input  wire [8:0]  an_n,
    output reg  [3:0]  dac = 4'd0,       // sigma-delta outputs A..D (shield IO0..IO3)
    output reg  [3:0]  cmp = 4'd0,       // comparator pins (shield IO4..IO7)
    input  wire [1:0]  sw,               // the board support package (design 6.11): SW0, SW1
    input  wire [3:0]  btn,              // BTN0..BTN3
    output reg  [5:0]  rgb = 6'd0        // LD4 r, g, b, LD5 r, g, b
);
    localparam [31:0] ID = 32'h46414E41, VERSION = 32'h00030001;

    wire clk = s_axi_aclk;
    reg  soft_rst = 1'b0;
    reg  bus_rst = 1'b1;                  // the AXI side: only the system reset
    reg  rst = 1'b1;                      // the engine and the outside world: also the reset register
    always @(posedge clk) begin
        bus_rst <= !s_axi_aresetn;
        rst     <= !s_axi_aresetn || soft_rst;
    end

    assign s_axi_bresp = 2'b00;
    assign s_axi_rresp = 2'b00;

    // ---- the engine ------------------------------------------------------------------------------
    reg         ax_valid = 1'b0;          // a write from the bus
    reg  [15:0] ax_addr = 16'd0;
    reg  [63:0] ax_data = 64'd0;
    reg         iw_valid = 1'b0;          // a write from an analog input (when the bus has none)
    reg  [7:0]  iw_slot = 8'd0;
    reg  [31:0] iw_data = 32'd0;
    reg         iw_key = 1'b0;            // the waiting write is a switch's or button's
    wire        wr_valid = ax_valid || iw_valid;
    wire [15:0] wr_addr = ax_valid ? ax_addr : {8'h00, iw_slot};
    wire [63:0] wr_data = ax_valid ? ax_data : {32'd0, iw_data};
    wire        wr_ready;
    reg         rd_en = 1'b0;
    reg  [15:0] rd_addr = 16'd0;
    wire        rd_valid;
    wire [63:0] rd_data;
    wire        idle, frame_done, ovl;
    wire [1:0]  mode;
    wire [127:0] chan;
    wire        cmp_v, cmp_dec;
    wire [7:0]  cmp_slot;
    wire        chan_v, chan_op;
    wire        slot_we;
    wire [7:0]  slot_addr;
    wire [31:0] slot_val;

    ac_engine engine (
        .clk(clk), .rst(rst),
        .wr_valid(wr_valid), .wr_ready(wr_ready), .wr_addr(wr_addr), .wr_data(wr_data),
        .rd_en(rd_en), .rd_addr(rd_addr), .rd_valid(rd_valid), .rd_data(rd_data),
        .idle(idle), .frame_done(frame_done), .mode_o(mode), .ovl_o(ovl),
        .chan_o(chan), .chan_v_o(chan_v), .chan_op_o(chan_op),
        .cmp_v_o(cmp_v), .cmp_slot_o(cmp_slot), .cmp_dec_o(cmp_dec),
        .slot_we_o(slot_we), .slot_addr_o(slot_addr), .slot_val_o(slot_val));

    always @(posedge clk)
        led <= {ovl, mode == 2'd2, mode == 2'd1, mode == 2'd0};

    // ---- the outside world's registers ------------------------------------------------------------
    reg  [7:0]  in_slot [0:8];
    reg  [8:0]  in_on = 9'd0;
    reg  [15:0] in_zero [0:8];
    reg  [15:0] in_raw [0:8];
    reg  [15:0] in_count [0:8];
    reg  [7:0]  pin_slot [0:3];
    reg  [3:0]  pin_on = 4'd0;
    reg  [15:0] dac_code [0:3];
    reg  [7:0]  key_slot [0:5];
    reg  [5:0]  key_on = 6'd0, key_neg = 6'd0;
    reg  [5:0]  key_state = 6'd0;          // debounced pins
    reg  [7:0]  led_slot [0:5];
    reg  [5:0]  led_on = 6'd0;
    reg  [15:0] led_code [0:5];
    reg         io_we = 1'b0;             // a bus write to 0xF0xx
    reg  [7:0]  io_a = 8'd0;
    reg  [31:0] io_d = 32'd0;

    // ---- writes: address and data together, one at a time -----------------------------------------
    reg  [31:0] lo = 32'd0;
    always @(posedge clk) begin
        s_axi_awready <= 1'b0;
        s_axi_wready  <= 1'b0;
        soft_rst      <= 1'b0;
        io_we         <= 1'b0;
        if (ax_valid && wr_ready) begin
            ax_valid     <= 1'b0;
            s_axi_bvalid <= 1'b1;
        end
        if (s_axi_bvalid && s_axi_bready)
            s_axi_bvalid <= 1'b0;
        if (s_axi_awvalid && s_axi_wvalid && !s_axi_awready && !s_axi_bvalid && !ax_valid && !bus_rst && !rst) begin
            s_axi_awready <= 1'b1;
            s_axi_wready  <= 1'b1;
            if (s_axi_awaddr[19]) begin
                if (s_axi_awaddr[3:2] == 2'd3 && s_axi_wdata[0])
                    soft_rst <= 1'b1;
                s_axi_bvalid <= 1'b1;
            end else if (!s_axi_awaddr[2]) begin
                lo <= s_axi_wdata;
                s_axi_bvalid <= 1'b1;
            end else if (s_axi_awaddr[18:11] == 8'hF0) begin
                io_we <= 1'b1;               // the outside world: never the engine
                io_a  <= s_axi_awaddr[10:3];
                io_d  <= lo;
                s_axi_bvalid <= 1'b1;
            end else begin
                ax_addr  <= s_axi_awaddr[18:3];
                ax_data  <= {s_axi_wdata, lo};
                ax_valid <= 1'b1;            // the response follows when the queue takes it
            end
        end
        if (bus_rst) begin
            ax_valid <= 1'b0;
            s_axi_bvalid <= 1'b0;
        end
    end

    integer i;
    always @(posedge clk) begin
        if (io_we && io_a[7:4] == 4'h0 && io_a[3:0] <= 4'd8) begin
            in_slot[io_a[3:0]] <= io_d[7:0];
            in_on[io_a[3:0]]   <= io_d[8];
            in_zero[io_a[3:0]] <= io_d[31:16];
        end
        if (io_we && io_a[7:2] == 6'b000100) begin
            pin_slot[io_a[1:0]] <= io_d[7:0];
            pin_on[io_a[1:0]]   <= io_d[8];
        end
        if (io_we && io_a[7:3] == 5'b01000 && io_a[2:0] <= 3'd5) begin
            key_slot[io_a[2:0]] <= io_d[7:0];
            key_on[io_a[2:0]]   <= io_d[8];
            key_neg[io_a[2:0]]  <= io_d[9];
        end
        if (io_we && io_a[7:3] == 5'b01010 && io_a[2:0] <= 3'd5) begin
            led_slot[io_a[2:0]] <= io_d[7:0];
            led_on[io_a[2:0]]   <= io_d[8];
        end
        if (rst) begin
            in_on  <= 9'd0;
            pin_on <= 4'd0;
            key_on <= 6'd0;  key_neg <= 6'd0;
            led_on <= 6'd0;
            for (i = 0; i < 6; i = i + 1) begin
                key_slot[i] <= 8'd0;
                led_slot[i] <= 8'd0;
            end
            for (i = 0; i <= 8; i = i + 1) begin
                in_slot[i] <= 8'd0;
                in_zero[i] <= 16'h8000;
            end
            for (i = 0; i < 4; i = i + 1)
                pin_slot[i] <= 8'd0;
        end
    end

    // ---- reads ------------------------------------------------------------------------------------
    reg  [31:0] hi = 32'd0;
    reg         r_wait = 1'b0;           // an engine read is under way
    reg         st_pop = 1'b0;           // the stream's oldest sample was read
    wire [63:0] st_q;                    // the stream's oldest sample
    wire [31:0] st_status;
    reg  [31:0] io_r;
    reg  [19:0] ar_q = 20'd0;            // the read address, registered before it is decoded (200 MHz)
    reg         ar_pend = 1'b0;
    wire [7:0]  ra = ar_q[10:3];
    always @(*) begin
        io_r = 32'd0;
        if (ra[7:4] == 4'h0 && ra[3:0] <= 4'd8)
            io_r = {in_count[ra[3:0]], in_raw[ra[3:0]]};
        else if (ra[7:2] == 6'b000100)
            io_r = {15'd0, cmp[ra[1:0]], 7'd0, pin_on[ra[1:0]], pin_slot[ra[1:0]]};
        else if (ra[7:2] == 6'b001000)
            io_r = {16'd0, dac_code[ra[1:0]]};
        else if (ra == 8'h30)
            io_r = st_status;
        else if (ra[7:3] == 5'b01000 && ra[2:0] <= 3'd5)
            io_r = {15'd0, key_state[ra[2:0]], 6'd0, key_neg[ra[2:0]], key_on[ra[2:0]], key_slot[ra[2:0]]};
        else if (ra[7:3] == 5'b01010 && ra[2:0] <= 3'd5)
            io_r = {led_code[ra[2:0]], 7'd0, led_on[ra[2:0]], led_slot[ra[2:0]]};
    end
    always @(posedge clk) begin
        s_axi_arready <= 1'b0;
        rd_en <= 1'b0;
        st_pop <= 1'b0;
        if (s_axi_rvalid && s_axi_rready)
            s_axi_rvalid <= 1'b0;
        if (r_wait && rd_valid) begin
            r_wait <= 1'b0;
            s_axi_rdata  <= rd_data[31:0];
            hi           <= rd_data[63:32];
            s_axi_rvalid <= 1'b1;
        end
        if (s_axi_arvalid && !s_axi_arready && !ar_pend && !s_axi_rvalid && !r_wait && !bus_rst && !rst) begin
            s_axi_arready <= 1'b1;
            ar_q    <= s_axi_araddr;
            ar_pend <= 1'b1;
        end
        if (ar_pend) begin
            ar_pend <= 1'b0;
            if (ar_q[19]) begin
                case (ar_q[3:2])
                    2'd0: s_axi_rdata <= ID;
                    2'd1: s_axi_rdata <= VERSION;
                    2'd2: s_axi_rdata <= CLK_HZ;
                    default: s_axi_rdata <= 32'd0;
                endcase
                s_axi_rvalid <= 1'b1;
            end else if (ar_q[2]) begin
                s_axi_rdata  <= hi;
                s_axi_rvalid <= 1'b1;
            end else if (ar_q[18:3] == 16'hF031) begin
                s_axi_rdata  <= st_q[31:0];  // the stream: A, B now, C, D at +4
                hi           <= st_q[63:32];
                st_pop       <= 1'b1;
                s_axi_rvalid <= 1'b1;
            end else if (ar_q[18:11] == 8'hF0) begin
                s_axi_rdata  <= io_r;
                hi           <= 32'd0;
                s_axi_rvalid <= 1'b1;
            end else begin
                rd_addr <= ar_q[18:3];
                rd_en   <= 1'b1;
                r_wait  <= 1'b1;
            end
        end
        if (bus_rst) begin
            r_wait <= 1'b0;
            ar_pend <= 1'b0;
            s_axi_rvalid <= 1'b0;
        end
    end

    // ---- switches and buttons (design 6.11): synchronised, debounced, written into their slots --------
    reg  [5:0]  ks1 = 6'd0, ks2 = 6'd0;
    reg  [20:0] kcnt [0:5];
    reg  [5:0]  key_pend = 6'd0;          // a write is due
    reg  [REFRESH_BITS-1:0] kref = 0;
    reg         key_ack = 1'b0;           // the write of key_ack_k went out
    reg  [2:0]  key_ack_k = 3'd0;
    wire [5:0]  key_due = key_pend & key_on;
    wire        key_go = |key_due;
    wire [2:0]  key_k = key_due[0] ? 3'd0 : key_due[1] ? 3'd1 : key_due[2] ? 3'd2 :
                        key_due[3] ? 3'd3 : key_due[4] ? 3'd4 : 3'd5;
    reg  [5:0]  key_set;
    integer q;
    always @(posedge clk) begin
        ks1 <= {btn, sw};
        ks2 <= ks1;
        kref <= kref + 1'b1;
        key_set = (kref == 0) ? key_on : 6'd0;
        for (q = 0; q < 6; q = q + 1) begin
            if (ks2[q] == key_state[q])
                kcnt[q] <= 21'd0;
            else if (kcnt[q] == DEBOUNCE - 1) begin
                kcnt[q] <= 21'd0;
                key_state[q] <= ks2[q];
                key_set[q] = 1'b1;
            end else
                kcnt[q] <= kcnt[q] + 21'd1;
            if (io_we && io_a == 8'h40 + q)
                key_set[q] = 1'b1;
        end
        key_pend <= (key_pend & ~((key_ack ? 6'd1 : 6'd0) << key_ack_k)) | key_set;
        if (rst) begin
            key_pend <= 6'd0;
            key_state <= 6'd0;
            for (q = 0; q < 6; q = q + 1) kcnt[q] <= 21'd0;
        end
    end

    // ---- analog inputs: XADC results into value slots ---------------------------------------------
    wire        s_valid;
    wire [3:0]  s_input;
    wire [15:0] s_raw;
    fanacom_xadc adc (.clk(clk), .an_p(an_p), .an_n(an_n), .s_valid(s_valid), .s_input(s_input), .s_raw(s_raw));

    integer j;
    reg                p1_v = 1'b0, p2_v = 1'b0;
    reg         [7:0]  p1_slot, p2_slot;
    reg  signed [17:0] p1_d;
    reg  signed [16:0] p2_c;
    always @(posedge clk) begin
        p1_v <= 1'b0;
        if (s_valid && s_input <= 4'd8) begin
            in_raw[s_input]   <= s_raw;
            in_count[s_input] <= in_count[s_input] + 16'd1;
            p1_v    <= in_on[s_input];
            p1_slot <= in_slot[s_input];
            p1_d    <= $signed({2'b00, s_raw}) - $signed({2'b00, in_zero[s_input]});
        end
        p2_v <= p1_v;
        p2_slot <= p1_slot;
        p2_c <= (p1_d > 18'sd40960) ? 17'sd40960 : (p1_d < -18'sd40960) ? -17'sd40960 : p1_d[16:0];
        key_ack <= 1'b0;
        if (p2_v && !(iw_valid && iw_key)) begin    // the latest result wins a write still waiting
            iw_valid <= 1'b1;                       // (but not a switch's: the input's next one comes soon)
            iw_key   <= 1'b0;
            iw_slot  <= p2_slot;
            iw_data  <= {p2_c[16:0], 15'd0};
        end else if (iw_valid && !ax_valid && wr_ready)
            iw_valid <= 1'b0;
        else if (!iw_valid && key_go) begin          // a switch or button, when no input result waits
            iw_valid  <= 1'b1;
            iw_key    <= 1'b1;
            iw_slot   <= key_slot[key_k];
            iw_data   <= key_state[key_k] ? 32'h40000000 : key_neg[key_k] ? 32'hC0000000 : 32'd0;
            key_ack   <= 1'b1;
            key_ack_k <= key_k;
        end
        if (rst) begin
            p1_v <= 1'b0;  p2_v <= 1'b0;  iw_valid <= 1'b0;  iw_key <= 1'b0;  key_ack <= 1'b0;
            for (j = 0; j <= 8; j = j + 1) begin
                in_raw[j] <= 16'd0;
                in_count[j] <= 16'd0;
            end
        end
    end

    // ---- DAC outputs: channel value x 0.8 (-1.25..+1.25 MU -> 0..65535), first-order sigma-delta --
    reg  [2:0]  ce = 3'd0;                // 25 MHz
    reg  signed [33:0] d_a [0:3], d_b [0:3], d_c [0:3], d_s [0:3];
    reg  [16:0] acc [0:3];
    integer c;
    always @(posedge clk) begin
        ce <= ce + 3'd1;
        for (c = 0; c < 4; c = c + 1) begin
            // 0.8 ~ 1 - 1/4 + 1/16 - 1/64 + 1/256 = 0.80078
            d_a[c] <= $signed(chan[32*c +: 32]) - ($signed(chan[32*c +: 32]) >>> 2);
            d_b[c] <= ($signed(chan[32*c +: 32]) >>> 4) - ($signed(chan[32*c +: 32]) >>> 6);
            d_c[c] <= $signed(chan[32*c +: 32]) >>> 8;
            d_s[c] <= d_a[c] + d_b[c] + d_c[c];
            dac_code[c] <= (d_s[c] >>> 15) > 34'sd32767 ? 16'hFFFF : (d_s[c] >>> 15) < -34'sd32767 ? 16'h0001
                          : d_s[c][30:15] + 16'h8000;
            if (ce == 3'd0) begin
                acc[c] <= {1'b0, acc[c][15:0]} + {1'b0, dac_code[c]};
                dac[c] <= acc[c][15:0] + dac_code[c] > 17'h0FFFF;
            end
        end
        if (rst) begin
            dac <= 4'd0;
            for (c = 0; c < 4; c = c + 1) acc[c] <= 17'd0;
        end
    end

    // ---- LEDs (design 6.11): each colour keeps its slot's last value and shines with it --------------
    reg         l_we = 1'b0;
    reg  [7:0]  l_addr = 8'd0;
    reg  [31:0] l_val = 32'd0;
    reg  [16:0] lacc [0:5];
    integer m;
    always @(posedge clk) begin
        l_we <= slot_we;  l_addr <= slot_addr;  l_val <= slot_val;
        for (m = 0; m < 6; m = m + 1) begin
            if (l_we && led_on[m] && l_addr == led_slot[m])     // Q2.30: dark below 0, full from +1 MU
                led_code[m] <= l_val[31] ? 16'd0 : l_val[30] ? 16'hFFFF : l_val[29:14];
            if (io_we && io_a == 8'h50 + m)
                led_code[m] <= 16'd0;
            if (ce == 3'd0) begin                                // a quarter of the current at full
                lacc[m] <= {1'b0, lacc[m][15:0]} + {3'b000, led_code[m][15:2]};
                rgb[m]  <= led_on[m] && ({1'b0, lacc[m][15:0]} + {3'b000, led_code[m][15:2]} > 17'h0FFFF);
            end
        end
        if (rst) begin
            rgb <= 6'd0;
            for (m = 0; m < 6; m = m + 1) begin lacc[m] <= 17'd0; led_code[m] <= 16'd0; end
        end
    end

    // ---- the stream: the channels after every decimation-th OP frame into a FIFO ------------------
    // A write of 0xF030 sets the decimation and empties the FIFO; the next OP frame is sampled. The bus
    // reads take samples out at 0xF031 (several clocks apart, so st_q always has the oldest one).
    reg  [31:0] st_decim = 32'd0, st_left = 32'd0;
    reg  [31:0] st_reload = 32'd0;       // decimation - 1, and st_left == 0, worked out a clock ahead
    reg         st_zero = 1'b1;          // (samples come at least a frame apart)
    reg  [11:0] st_wp = 12'd0, st_rp = 12'd0;
    reg  [12:0] st_count = 13'd0;
    reg  [15:0] st_lost = 16'd0;
    reg         st_we = 1'b0;
    reg  [63:0] st_wd = 64'd0;
    reg  [63:0] st_rd = 64'd0;
    (* ram_style = "block" *) reg [63:0] st_mem [0:2047];
    assign st_q = st_rd;
    assign st_status = {st_lost, 3'd0, st_count};
    always @(posedge clk) begin
        if (st_we)
            st_mem[st_wp[10:0]] <= st_wd;
        st_rd <= st_mem[st_rp[10:0]];
    end
    always @(posedge clk) begin
        st_we <= 1'b0;
        st_reload <= st_decim - 32'd1;
        st_zero   <= st_left == 32'd0;
        if (chan_v && chan_op && st_decim != 32'd0) begin
            if (st_zero) begin
                st_left <= st_reload;
                if (st_count[11]) begin              // 2,048 in: full
                    if (st_lost != 16'hFFFF) st_lost <= st_lost + 16'd1;
                end else begin
                    st_we <= 1'b1;
                    st_wd <= {chan[127:112], chan[95:80], chan[63:48], chan[31:16]};
                end
            end else
                st_left <= st_left - 32'd1;
        end
        if (st_we)
            st_wp <= st_wp + 12'd1;
        if (st_pop && st_wp != st_rp)
            st_rp <= st_rp + 12'd1;
        st_count <= {1'b0, st_wp - st_rp};
        if (io_we && io_a == 8'h30) begin
            st_decim <= io_d;
            st_reload <= io_d - 32'd1;
            st_zero  <= 1'b1;
            st_left  <= 32'd0;
            st_wp    <= 12'd0;
            st_rp    <= 12'd0;
            st_lost  <= 16'd0;
            st_we    <= 1'b0;
        end
        if (rst) begin
            st_decim <= 32'd0;  st_left <= 32'd0;  st_wp <= 12'd0;  st_rp <= 12'd0;  st_lost <= 16'd0;  st_we <= 1'b0;
        end
    end

    // ---- comparator pins ------------------------------------------------------------------------
    reg        k_v = 1'b0, k_dec = 1'b0;
    reg  [7:0] k_slot = 8'd0;
    integer k;
    always @(posedge clk) begin
        k_v <= cmp_v;  k_slot <= cmp_slot;  k_dec <= cmp_dec;
        for (k = 0; k < 4; k = k + 1)
            if (k_v && pin_on[k] && k_slot == pin_slot[k])
                cmp[k] <= k_dec;
        if (rst) cmp <= 4'd0;
    end
endmodule
