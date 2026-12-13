// FANACOM - the engine (design section 4, RTL structure 4.8).
//
// Once per frame the engine works through the active bank's stream of term pairs. Every element
// starts on a pair of its own; a pair's two words are input terms (value slot x coefficient) that
// the two MAC lanes compute in the same clock. After an element's last pair its unit computes the
// output (summer, multiplier, function, comparator, scale, integrator, generator) and writes the
// value slot. An element whose input is still being computed waits (pending bit per slot), so the
// order is exactly that of the C# model: bit-exact with AnalogComputer.Engine.Engine
// (semi-implicit integration, decision D6).
//
// The host writes through a queue that is applied only between frames, so a frame never sees half
// a change. Addresses and formats: AnalogComputer.Engine.HardwareImage.
`timescale 1ns / 1ps

module ac_engine (
    input  logic        clk,
    input  logic        rst,
    // host writes (queued, applied between frames)
    input  logic        wr_valid,
    output logic        wr_ready,
    input  logic [15:0] wr_addr,
    input  logic [63:0] wr_data,
    // host reads: rd_data two clocks after rd_en
    input  logic        rd_en,
    input  logic [15:0] rd_addr,
    output logic        rd_valid,
    output logic [63:0] rd_data,
    // status
    output logic        idle,        // no frame running, nothing queued, no frames left to step
    output logic        frame_done,  // one clock at the end of every frame
    output logic [1:0]  mode_o,      // mode of the last frame: 0 IC, 1 OP, 2 HOLD (for lamps)
    output logic        ovl_o,       // an overload since the run started
    output logic [127:0] chan_o,     // the capture's four channels after every frame, A in [31:0] (DAC outputs)
    output logic        chan_v_o,    // one clock: chan_o has the values after a frame (the stream)
    output logic        chan_op_o,   // that frame was an OP frame
    output logic        cmp_v_o,     // a comparator decided: its output slot and whether its control was >= 0
    output logic [7:0]  cmp_slot_o,
    output logic        cmp_dec_o,
    output logic        slot_we_o,   // a value slot was written (result or host), a clock later: the LEDs (6.11)
    output logic [7:0]  slot_addr_o,
    output logic [31:0] slot_val_o
);

    // ---- formats (design 4.4) -------------------------------------------------------------------
    localparam logic signed [63:0] ONE      = 64'sd1 <<< 30;                 // 1 machine unit, Q2.30
    localparam logic signed [63:0] LIM      = ONE + (ONE >>> 2);             // outputs limited at 1.25
    localparam logic signed [63:0] ST_ONE   = 64'sd1 <<< 46;                 // state, Q2.46
    localparam logic signed [63:0] ST_LIM   = ST_ONE + (ST_ONE >>> 2);

    localparam logic [1:0] M_IC = 2'd0, M_OP = 2'd1, M_HOLD = 2'd2;
    localparam logic [2:0] K_SUM = 3'd0, K_INT = 3'd1, K_MUL = 3'd2, K_FUN = 3'd3,
                           K_CMP = 3'd4, K_SCL = 3'd5, K_GEN = 3'd6;

    // clocks from issuing an element's last pair to its result entering the writeback (see the stages);
    // an element that reads the result can issue T + 4 clocks after (HardwareImage.Latency)
    localparam int T_S = 7, T_M = 15, T_G = 18;

    // ---- host write queue ------------------------------------------------------------------------
    (* ram_style = "block" *) logic [79:0] fifo_mem [0:511];
    logic [9:0]  f_wp, f_rp;
    logic        f_empty, q_valid, q1v, q2v, go, mx_upd, end_r;
    logic [15:0] q_addr;
    logic [63:0] q_data;
    assign f_empty  = (f_wp == f_rp);
    logic        f_empty_r, wacc_d, wr_ready_r;
    assign wr_ready = wr_ready_r;           // from the last clock's fill: room for the one write in between

    always_ff @(posedge clk) begin
        if (wr_valid && wr_ready)
            fifo_mem[f_wp[8:0]] <= {wr_addr, wr_data};
    end

    // ---- state -----------------------------------------------------------------------------------
    typedef enum logic [1:0] { S_IDLE, S_PREP, S_RUN, S_END } state_t;
    state_t      st;
    logic        bank;                         // active table bank
    logic [9:0]  pair_count [0:1];
    logic [9:0]  pc_cur;                       // pair_count[bank], a clock old
    logic [31:0] period, period_m1, tcount, steps, late, frames, run_frames, fclk, last_clocks, max_clocks;
    logic        due;
    logic [1:0]  fmode, last_mode, requested;  // mode of this frame, of the last frame, by hand
    logic [1:0]  seq;                          // 0 none, 1 repetitive, 2 single
    logic [1:0]  sphase;
    logic [31:0] sleft, ic_frames, op_frames;
    logic        sleft_z;                      // sleft == 0, a clock old (sleft rests that long)
    logic [31:0] sleft_m1, ic_m1, op_m1;         // sleft - 1 etc., a clock old
    logic [1:0]  nm_r, n_seq_r, n_phase_r, n_req_r;
    logic [31:0] n_left_r;
    logic        any_ovl;
    logic        cap_act;                      // the capture reads the frame's values (4.6)
    logic        rs_f;                         // the frame started a run (OP after IC)
    logic [255:0] pending, overload, pvalid;

    logic signed [47:0] istate [0:15];          // integrator states, Q2.46
    logic [43:0] gain [0:1][0:15];              // k0 h 2^50
    logic [47:0] phase [0:3];                   // generator phases
    logic [47:0] gstep [0:1][0:3];
    logic signed [24:0] gamp [0:1][0:3];
    logic [1:0]  gwave [0:1][0:3];

    logic host_busy;
    assign host_busy = !f_empty_r || wacc_d || q1v || q2v || q_valid;   // conservative, from registers
    logic idle_c;
    assign idle_c = (st == S_IDLE) && !host_busy && !go && !mx_upd && !frame_done && !cap_act && (period != 0 || steps == 0);
    always_ff @(posedge clk) idle <= idle_c && !rst;

    // ---- the sequencer: the mode of the next frame, as Engine.NextMode -------------------------
    logic [1:0]  nm, n_seq, n_phase, n_req;
    logic [31:0] n_left;
    always_comb begin
        nm = requested; n_seq = seq; n_phase = sphase; n_left = sleft; n_req = requested;
        if (seq != 2'd0) begin
            if (sleft_z) begin
                if (sphase == M_IC) begin
                    n_phase = M_OP; n_left = op_m1;
                end else if (seq == 2'd1) begin
                    n_phase = M_IC; n_left = ic_m1;
                end else begin
                    n_seq = 2'd0; n_req = M_HOLD;
                end
            end else
                n_left = sleft_m1;
            nm = (n_seq != 2'd0) ? n_phase : M_HOLD;
        end
    end

    logic start;

    logic        pop;
    logic [79:0] q1;
    assign pop = (st == S_IDLE) && !f_empty && !go && !frame_done && !cap_act;  // between frames, after the capture
    always_ff @(posedge clk) begin
        if (pop) q1 <= fifo_mem[f_rp[8:0]];
        {q_addr, q_data} <= q1;
    end
    assign start = (st == S_IDLE) && !go && !host_busy && (period == 0 ? steps != 0 : due);   // go: a clock later

    // ---- pair memories ---------------------------------------------------------------------------
    (* ram_style = "block" *) logic [35:0] w0_ram [0:1023];
    (* ram_style = "block" *) logic [35:0] w1_ram [0:1023];
    (* ram_style = "block" *) logic [16:0] in_ram [0:1023];

    logic [9:0]  fa;                 // next pair to fetch
    logic        fetching, f0v, f1v, hv;
    logic [35:0] w0_0, w1_0, w0_1, w1_1, w0_h, w1_h;
    logic [16:0] in_0, in_1, in_h;
    logic        ce;

    always_ff @(posedge clk) begin
        if (ce) begin
            w0_0 <= w0_ram[{bank, fa[8:0]}];
            w1_0 <= w1_ram[{bank, fa[8:0]}];
            in_0 <= in_ram[{bank, fa[8:0]}];
            w0_1 <= w0_0;
            w1_1 <= w1_0;
            in_1 <= in_0;
            w0_h <= w0_1;
            w1_h <= w1_1;
            in_h <= in_1;
        end
    end

    // ---- the head pair: wait or issue -------------------------------------------------------------
    function automatic logic class_ok(input logic [1:0] cls, input logic [1:0] mode);
        return cls == 2'd0 || (cls == 2'd1 && mode == M_IC) || (cls == 2'd2 && mode == M_OP);
    endfunction

    logic        h_use0, h_use1, h_first, h_last, h_suppress, h_hazard, h_resv, stall, issue, issue_last;
    logic [7:0]  h_s0, h_s1, h_out;
    logic [2:0]  h_kind;
    logic [3:0]  h_unit;
    logic [4:0]  h_t;
    logic [19:0] res;                // res[k]: a result reaches the writeback k clocks from now
    logic [8:0]  n_iss, n_ret;      // elements issued and retired: none in flight when equal

    // The pending bits are looked up a clock ahead, for the pair in stage 1 and for the head, and
    // registered. A bit is set the clock after its element issued, so the elements issued one and two
    // clocks ago are compared directly. A bit cleared meanwhile only costs a clock of waiting.
    logic [1:0]  lk1, lkh, lk;
    logic        ce_d, lo1_v, w1d_v;
    logic [7:0]  w1d_slot;           // the writeback of a clock ago (set with the writeback)
    logic [7:0]  lo1_slot;
    function automatic logic busy(input logic [7:0] s, input logic [255:0] pend, input logic iss, input logic [7:0] out,
                                  input logic v1, input logic [7:0] s1);
        return pend[s] || (iss && out == s) || (v1 && s1 == s);
    endfunction
    always_ff @(posedge clk) begin
        lk1 <= {busy(w1_1[32:25], pending, issue_last, h_out, lo1_v, lo1_slot), busy(w0_1[32:25], pending, issue_last, h_out, lo1_v, lo1_slot)};
        // a stalled head issues nothing, so its bits can only fall: when the slot was written a clock ago
        lkh <= {lk[1] && !(w1d_v && w1d_slot == w1_h[32:25]), lk[0] && !(w1d_v && w1d_slot == w0_h[32:25])};
        ce_d <= ce;
        lo1_v <= issue_last;  lo1_slot <= h_out;
        if (rst) lo1_v <= 1'b0;
    end
    assign lk = ce_d ? lk1 : lkh;

    assign h_s0   = w0_h[32:25];
    assign h_s1   = w1_h[32:25];
    assign h_use0 = w0_h[33] && class_ok(w0_h[35:34], fmode);
    assign h_use1 = w1_h[33] && class_ok(w1_h[35:34], fmode);
    assign h_unit = in_h[3:0];
    assign h_out  = in_h[11:4];
    assign h_kind = in_h[14:12];
    assign h_last = in_h[15];
    assign h_first = in_h[16];
    assign h_suppress = (h_kind == K_INT) && (fmode == M_HOLD);    // integrators stand still in HOLD
    assign h_hazard = (h_use0 && lk[0]) || (h_use1 && lk[1]);
    assign h_t = (h_kind == K_GEN) ? 5'(T_G) : (h_kind == K_SUM || h_kind == K_SCL || h_kind == K_CMP) ? 5'(T_S) : 5'(T_M);
    assign h_resv = h_last && ((h_kind == K_GEN) ? res[T_G] : (h_kind == K_SUM || h_kind == K_SCL || h_kind == K_CMP) ? res[T_S] : res[T_M]);
    assign stall = hv && !h_suppress && (h_hazard || h_resv);
    assign issue = hv && !stall && !h_suppress;
    assign issue_last = issue && h_last;
    assign ce = !stall;

    // ---- MAC lanes: P1 issue, P2 value read, P3..P5 multiply, accumulate ---------------------------
    (* ram_style = "distributed" *) logic [31:0] vram0 [0:255];
    (* ram_style = "distributed" *) logic [31:0] vram1 [0:255];
    (* ram_style = "distributed" *) logic [31:0] vram2 [0:255];
    (* ram_style = "distributed" *) logic [31:0] vram3 [0:255];   // the capture's copy

    logic        p1_v, p1_first, p1_last;
    logic [7:0]  p1_s0, p1_s1, p1_out;
    logic signed [24:0] p1_c0, p1_c1;
    logic [2:0]  p1_kind;
    logic [3:0]  p1_unit;

    logic        p2_v, p2_first, p2_last;
    logic signed [31:0] p2_v0, p2_v1;
    logic signed [24:0] p2_c0, p2_c1;
    logic [2:0]  p2_kind;  logic [3:0] p2_unit;  logic [7:0] p2_out;

    logic        p3_v, p3_first, p3_last;  logic [2:0] p3_kind;  logic [3:0] p3_unit;  logic [7:0] p3_out;
    logic        p4_v, p4_first, p4_last;  logic [2:0] p4_kind;  logic [3:0] p4_unit;  logic [7:0] p4_out;
    logic [43:0] e_gain;             // the integrator's gain, looked up with its last pair
    logic        p5_v, p5_first, p5_last;  logic [2:0] p5_kind;  logic [3:0] p5_unit;  logic [7:0] p5_out;
    logic signed [56:0] m0_3, m1_3, m0_4, m1_4;
    logic signed [37:0] m0_5, m1_5;

    // rounding everywhere: (m + 2^(k-1)) >> k = (m >> k) + bit k-1, a short add with a carry in
    logic signed [37:0] t0, t1;
    assign t0 = m0_5;                // (v c + 2^19) >> 20, Engine.TermValue
    assign t1 = m1_5;

    // the element token (E0): sum of the terms, the first two terms on their own
    logic        e_v;
    logic [2:0]  e_kind;  logic [3:0] e_unit;  logic [7:0] e_out;
    logic signed [41:0] e_sum;
    logic signed [37:0] e_a, e_b;

    always_ff @(posedge clk) begin
        p1_v <= issue;
        p1_first <= h_first;  p1_last <= h_last;
        p1_s0 <= h_s0;  p1_s1 <= h_s1;
        p1_c0 <= h_use0 ? signed'(w0_h[24:0]) : 25'sd0;     // an unused word adds nothing
        p1_c1 <= h_use1 ? signed'(w1_h[24:0]) : 25'sd0;
        p1_kind <= h_kind;  p1_unit <= h_unit;  p1_out <= h_out;

        p2_v <= p1_v;  p2_first <= p1_first;  p2_last <= p1_last;
        p2_v0 <= vram0[p1_s0];
        p2_v1 <= vram1[p1_s1];
        p2_c0 <= p1_c0;  p2_c1 <= p1_c1;
        p2_kind <= p1_kind;  p2_unit <= p1_unit;  p2_out <= p1_out;

        p3_v <= p2_v;  p3_first <= p2_first;  p3_last <= p2_last;
        p3_kind <= p2_kind;  p3_unit <= p2_unit;  p3_out <= p2_out;
        m0_3 <= p2_v0 * p2_c0;
        m1_3 <= p2_v1 * p2_c1;

        p4_v <= p3_v;  p4_first <= p3_first;  p4_last <= p3_last;
        p4_kind <= p3_kind;  p4_unit <= p3_unit;  p4_out <= p3_out;
        m0_4 <= m0_3;
        m1_4 <= m1_3;

        p5_v <= p4_v;  p5_first <= p4_first;  p5_last <= p4_last;
        p5_kind <= p4_kind;  p5_unit <= p4_unit;  p5_out <= p4_out;
        m0_5 <= 38'(m0_4 >>> 20) + 38'(m0_4[19]);
        m1_5 <= 38'(m1_4 >>> 20) + 38'(m1_4[19]);

        e_v <= p5_v && p5_last;
        if (p5_v) begin
            e_kind <= p5_kind;  e_unit <= p5_unit;  e_out <= p5_out;  e_gain <= gain[bank][p5_unit];
            if (p5_first) begin
                if (p5_kind == K_SUM || p5_kind == K_INT)
                    e_sum <= 42'(t0) + 42'(t1);
                else begin
                    e_sum <= '0;
                    e_a <= t0;
                    e_b <= t1;
                end
            end else
                e_sum <= e_sum + 42'(t0) + 42'(t1);
        end
        if (rst)
            {p1_v, p2_v, p3_v, p4_v, p5_v, e_v} <= '0;
    end

    // ---- element units -----------------------------------------------------------------------------
    function automatic logic signed [31:0] clamp_lim(input logic signed [43:0] x);
        if (x > 44'(LIM)) return 32'(LIM);
        if (x < -44'(LIM)) return -32'(LIM);
        return x[31:0];
    endfunction

    // short: summer, scale, comparator (result at T_S)
    logic        s_v;
    logic [7:0]  s_out;
    logic signed [43:0] s_raw;
    always_ff @(posedge clk) begin
        s_v <= e_v && (e_kind == K_SUM || e_kind == K_SCL || e_kind == K_CMP);
        s_out <= e_out;
        cmp_v_o <= e_v && e_kind == K_CMP && !rst;
        cmp_slot_o <= e_out;
        cmp_dec_o <= e_sum >= 0;
        case (e_kind)
            K_SUM:   s_raw <= -44'(e_sum);
            K_SCL:   s_raw <= 44'(e_a);
            default: s_raw <= (e_sum >= 0) ? 44'(e_a) : 44'(e_b);
        endcase
        if (rst) s_v <= 1'b0;
    end

    // multiplier: (clamp(a) clamp(b) + 2^29) >> 30, padded to T_M (stage k is clock 6 + k)
    logic        mu_v [1:9];
    logic [7:0]  mu_out [1:9];
    logic signed [37:0] mu_ax, mu_bx;
    logic        mu_ao, mu_au, mu_bo, mu_bu;
    logic signed [31:0] mu_a, mu_b;
    logic signed [63:0] mu_m3, mu_m4, mu_m5;
    logic signed [43:0] mu_r [6:9];
    always_ff @(posedge clk) begin
        mu_v[1] <= e_v && e_kind == K_MUL;
        mu_out[1] <= e_out;
        for (int k = 2; k <= 9; k++) begin
            mu_v[k] <= mu_v[k-1];
            mu_out[k] <= mu_out[k-1];
        end
        mu_ax <= e_a;  mu_ao <= e_a > 38'(LIM);  mu_au <= e_a < -38'(LIM);
        mu_bx <= e_b;  mu_bo <= e_b > 38'(LIM);  mu_bu <= e_b < -38'(LIM);
        mu_a <= mu_ao ? 32'(LIM) : mu_au ? -32'(LIM) : mu_ax[31:0];
        mu_b <= mu_bo ? 32'(LIM) : mu_bu ? -32'(LIM) : mu_bx[31:0];
        mu_m3 <= mu_a * mu_b;
        mu_m4 <= mu_m3;
        mu_m5 <= mu_m4;
        mu_r[6] <= 44'(mu_m5 >>> 30) + 44'(mu_m5[29]);
        for (int k = 7; k <= 9; k++) mu_r[k] <= mu_r[k-1];
        if (rst) for (int k = 1; k <= 9; k++) mu_v[k] <= 1'b0;
    end

    // function generator: table lookup with linear interpolation (Engine.Lookup)
    (* ram_style = "block" *) logic [31:0] fram [0:16383];
    logic        fu_v [1:9];
    logic [7:0]  fu_out [1:9];
    logic [1:0]  fu_fn1, fu_fn;
    logic signed [31:0] fu_x;
    logic [31:0] fu_u;
    logic [9:0]  fu_idx;
    logic [21:0] fu_frac [2:5];
    logic [31:0] fu_q0, fu_q1, fu_y0, fu_y1;
    logic signed [32:0] fu_d;
    logic signed [32:0] fu_y0d [5:8];
    logic signed [56:0] fu_m6, fu_m7, fu_m8;
    logic signed [43:0] fu_r9;
    logic        fa_we;
    logic [13:0] fa_waddr;
    logic [31:0] fa_wdata;
    assign fu_u = 32'(fu_x) + 32'(ONE);     // x + 1: 0 .. 2^31

    always_ff @(posedge clk) begin
        if (fa_we) fram[fa_waddr] <= fa_wdata;
    end
    always_ff @(posedge clk) begin
        fu_q0 <= fram[{bank, fu_fn, 1'b0, fu_idx}];
        fu_y0 <= fu_q0;
    end
    always_ff @(posedge clk) begin
        fu_q1 <= fram[{bank, fu_fn, 11'({1'b0, fu_idx} + 11'd1)}];
        fu_y1 <= fu_q1;
    end

    always_ff @(posedge clk) begin
        fu_v[1] <= e_v && e_kind == K_FUN;
        fu_out[1] <= e_out;
        for (int k = 2; k <= 9; k++) begin
            fu_v[k] <= fu_v[k-1];
            fu_out[k] <= fu_out[k-1];
        end
        fu_fn1 <= e_unit[1:0];
        fu_x <= (e_a > 38'(ONE)) ? 32'(ONE) : (e_a < -38'(ONE)) ? -32'(ONE) : e_a[31:0];
        fu_fn <= fu_fn1;
        fu_idx <= fu_u[31] ? 10'd1023 : fu_u[30:21];
        fu_frac[2] <= fu_u[31] ? 22'h200000 : {1'b0, fu_u[20:0]};
        for (int k = 3; k <= 5; k++) fu_frac[k] <= fu_frac[k-1];
        fu_d <= signed'({fu_y1[31], fu_y1}) - signed'({fu_y0[31], fu_y0});
        fu_y0d[5] <= signed'({fu_y0[31], fu_y0});
        for (int k = 6; k <= 8; k++) fu_y0d[k] <= fu_y0d[k-1];
        fu_m6 <= fu_d * signed'({1'b0, fu_frac[5]});
        fu_m7 <= fu_m6;
        fu_m8 <= fu_m7;
        fu_r9 <= 44'(fu_y0d[8]) + 44'(fu_m8 >>> 21) + 44'(fu_m8[20]);
        if (rst) for (int k = 1; k <= 9; k++) fu_v[k] <= 1'b0;
    end

    // integrator: state += (sum G + 2^33) >> 34 in OP, state = IC sum << 16 in IC; y = -state
    logic        in_v [1:9];
    logic [7:0]  in_out [1:9];
    logic [3:0]  in_unit [1:9];
    logic        in_ic;
    logic signed [47:0] in_st [1:6];
    logic signed [41:0] in_sum [1:6];
    logic signed [44:0] in_g1;
    logic signed [86:0] in_m2, in_m3, in_m4, in_m5, in_m6;
    logic signed [59:0] in_s7, in_s8;
    logic        in_ovs8, in_ovs9, in_hi8, in_lo8;
    logic signed [43:0] in_r9;
    logic signed [47:0] in_new;     // the new state, written with the result
    logic [15:0] in_we9;

    always_ff @(posedge clk) begin
        in_v[1] <= e_v && e_kind == K_INT;
        in_out[1] <= e_out;
        in_unit[1] <= e_unit;
        for (int k = 2; k <= 9; k++) begin
            in_v[k] <= in_v[k-1];
            in_out[k] <= in_out[k-1];
            in_unit[k] <= in_unit[k-1];
        end
        in_ic <= fmode == M_IC;
        in_st[1] <= istate[e_unit];
        in_g1 <= signed'({1'b0, e_gain});
        in_sum[1] <= e_sum;
        for (int k = 2; k <= 6; k++) begin
            in_st[k] <= in_st[k-1];
            in_sum[k] <= in_sum[k-1];
        end
        in_m2 <= in_sum[1] * in_g1;
        in_m3 <= in_m2;
        in_m4 <= in_m3;
        in_m5 <= in_m4;
        in_m6 <= in_m5;
        in_s7 <= in_ic ? (60'(in_sum[6]) <<< 16) : 60'(in_st[6]) + 60'(in_m6 >>> 34) + 60'(in_m6[33]);
        in_ovs8 <= (in_s7 > 60'(ST_ONE)) || (in_s7 < -60'(ST_ONE));
        in_hi8 <= in_s7 > 60'(ST_LIM);
        in_lo8 <= in_s7 < -60'(ST_LIM);
        in_s8 <= in_s7;
        in_ovs9 <= in_ovs8;
        in_r9 <= in_hi8 ? -44'(LIM) : in_lo8 ? 44'(LIM) : -(44'(in_s8 >>> 16) + 44'(in_s8[15]));   // the limit state is exactly LIM << 16
        in_new <= in_hi8 ? ST_LIM[47:0] : in_lo8 ? 48'(-ST_LIM) : in_s8[47:0];
        in_we9 <= in_v[8] ? (16'd1 << in_unit[8]) : 16'd0;
        if (rst) for (int k = 1; k <= 9; k++) in_v[k] <= 1'b0;
    end

    // signal generator: amplitude x wave(phase) (Engine.Wave, Engine.Interpolate)
    logic [31:0] sine_rom [0:1024];
    `include "ac_sine_table.svh"
    initial begin
        for (int k = 0; k <= 1024; k++)
            sine_rom[k] = SINE[k];
    end

    logic        ge_v [1:12];
    logic [7:0]  ge_out [1:12];
    logic [47:0] ge_ph1, ge_ph2, ge_ph3, ge_ph4, ge_ph5, ge_ph6, ge_ph7;
    logic [1:0]  ge_wf [1:8];
    logic signed [24:0] ge_amp [1:9];
    logic [31:0] ge_q0, ge_q1, ge_y0, ge_y1;
    logic signed [32:0] ge_d, ge_y0_4, ge_y0_5, ge_y0_6, ge_y0_7;
    logic signed [55:0] ge_m5, ge_m6, ge_m7;
    logic signed [32:0] ge_w8;
    logic signed [57:0] ge_a9, ge_a10, ge_a11;
    logic signed [43:0] ge_r12;

    always_ff @(posedge clk) begin
        ge_q0 <= sine_rom[ge_ph1[47:38]];
        ge_y0 <= ge_q0;
    end
    always_ff @(posedge clk) begin
        ge_q1 <= sine_rom[11'(ge_ph1[47:38]) + 11'd1];
        ge_y1 <= ge_q1;
    end

    always_ff @(posedge clk) begin
        ge_v[1] <= e_v && e_kind == K_GEN;
        ge_out[1] <= e_out;
        for (int k = 2; k <= 12; k++) begin
            ge_v[k] <= ge_v[k-1];
            ge_out[k] <= ge_out[k-1];
        end
        ge_ph1 <= phase[e_unit[1:0]];
        ge_wf[1] <= gwave[bank][e_unit[1:0]];
        ge_amp[1] <= gamp[bank][e_unit[1:0]];
        for (int k = 2; k <= 8; k++) ge_wf[k] <= ge_wf[k-1];
        for (int k = 2; k <= 9; k++) ge_amp[k] <= ge_amp[k-1];
        ge_ph2 <= ge_ph1;  ge_ph3 <= ge_ph2;  ge_ph4 <= ge_ph3;
        ge_ph5 <= ge_ph4;  ge_ph6 <= ge_ph5;  ge_ph7 <= ge_ph6;
        // stage 4: the ROM's two points are out
        ge_d <= signed'({ge_y1[31], ge_y1}) - signed'({ge_y0[31], ge_y0});
        ge_y0_4 <= signed'({ge_y0[31], ge_y0});
        ge_m5 <= ge_d * signed'({1'b0, ge_ph4[37:16]});
        ge_y0_5 <= ge_y0_4;
        ge_m6 <= ge_m5;
        ge_y0_6 <= ge_y0_5;
        ge_m7 <= ge_m6;
        ge_y0_7 <= ge_y0_6;
        case (ge_wf[7])
            2'd0:    ge_w8 <= ge_y0_7 + 33'(ge_m7 >>> 22) + 33'(ge_m7[21]);                  // sine
            2'd1:    ge_w8 <= signed'({2'b00, ge_ph7[47:17]}) - 33'(ONE);                     // ramp
            default: ge_w8 <= ge_ph7[47] ? -33'(ONE) : 33'(ONE);                             // square
        endcase
        ge_a9 <= ge_w8 * ge_amp[8];
        ge_a10 <= ge_a9;
        ge_a11 <= ge_a10;
        ge_r12 <= 44'(ge_a11 >>> 20) + 44'(ge_a11[19]);
        if (rst) for (int k = 1; k <= 12; k++) ge_v[k] <= 1'b0;
    end

    // ---- writeback ---------------------------------------------------------------------------------
    // WB: the one result of this clock (the reservations keep them apart)
    logic        wb_v, wb_ovs;
    logic [7:0]  wb_slot;
    logic signed [43:0] wb_raw;
    always_ff @(posedge clk) begin
        wb_v <= s_v || mu_v[9] || fu_v[9] || in_v[9] || ge_v[12];
        wb_ovs <= in_v[9] && in_ovs9;
        if (s_v)           begin wb_slot <= s_out;      wb_raw <= s_raw; end
        else if (mu_v[9])  begin wb_slot <= mu_out[9];  wb_raw <= mu_r[9]; end
        else if (fu_v[9])  begin wb_slot <= fu_out[9];  wb_raw <= fu_r9; end
        else if (in_v[9])  begin wb_slot <= in_out[9];  wb_raw <= in_r9; end
        else               begin wb_slot <= ge_out[12]; wb_raw <= ge_r12; end
        if (rst) wb_v <= 1'b0;
    end

    // W1: limited value and overload; the value slot is written and its pending bit cleared at its end
    // W2: |y| and the overload lamp; W3: the peak compared, written at its end
    logic        w1_v, w1_ovl, w2_v, w2_ovl, w3_v, w3_pv, w4_v, w4_upd;
    logic [7:0]  w1_slot, w2_slot, w3_slot, w4_slot;
    logic signed [31:0] w1_val;
    logic [31:0] w2_abs, w3_abs, w3_old, w4_abs;
    logic [31:0] peak_old;
    always_ff @(posedge clk) begin
        w1_v <= wb_v;
        w1_slot <= wb_slot;
        w1_val <= clamp_lim(wb_raw);
        w1d_v <= w1_v;
        w1d_slot <= w1_slot;
        w1_ovl <= wb_ovs || (wb_raw > 44'(ONE)) || (wb_raw < -44'(ONE));
        w2_v <= w1_v;
        w2_slot <= w1_slot;
        w2_abs <= w1_val[31] ? 32'(-w1_val) : 32'(w1_val);
        w2_ovl <= w1_ovl;
        w3_v <= w2_v;
        w3_slot <= w2_slot;
        w3_abs <= w2_abs;
        w3_old <= peak_old;
        w3_pv <= pvalid[w2_slot];
        w4_v <= w3_v;
        w4_slot <= w3_slot;
        w4_abs <= w3_abs;
        w4_upd <= !w3_pv || w3_abs > w3_old;
        if (rst) {w1_v, w2_v, w3_v, w4_v, w1d_v} <= '0;
    end

    // value slots: three copies (lane 0, lane 1, host), written by the writeback or the host
    logic        v_we;
    logic [7:0]  v_waddr;
    logic [31:0] v_wdata;
    always_ff @(posedge clk) begin
        slot_we_o   <= v_we && !rst;
        slot_addr_o <= v_waddr;
        slot_val_o  <= v_wdata;
        if (v_we) begin
            vram0[v_waddr] <= v_wdata;
            vram1[v_waddr] <= v_wdata;
            vram2[v_waddr] <= v_wdata;
            vram3[v_waddr] <= v_wdata;
        end
    end

    // peaks: two copies (the compare, the host)
    (* ram_style = "distributed" *) logic [31:0] peak_ram [0:255];
    (* ram_style = "distributed" *) logic [31:0] peak_host [0:255];
    assign peak_old = peak_ram[w2_slot];
    always_ff @(posedge clk) begin
        if (w4_v && w4_upd) begin       // a slot is written once a frame: no forwarding needed
            peak_ram[w4_slot] <= w4_abs;
            peak_host[w4_slot] <= w4_abs;
        end
    end

    // ---- host writes, frames, bookkeeping ---------------------------------------------------------
    logic [15:0] qa;
    logic [63:0] qd;
    logic [15:0] qc;                 // control writes 0x0100..0x010F, one-hot
    logic [31:0] q_gain;             // gain writes, one-hot over bank and integrator
    logic        q_val, q_gen;
    always_ff @(posedge clk) begin
        qa <= q_addr;                // out of the block RAM's register into the fabric
        qd <= q_data;
        qc <= (q2v && q_addr[15:4] == 12'h010) ? (16'd1 << q_addr[3:0]) : 16'd0;
        q_gain <= (q2v && q_addr[15:5] == 11'b0000_0010_000) ? (32'd1 << q_addr[4:0]) : 32'd0;
        q_gen <= q2v && q_addr[15:5] == 11'b0000_0010_010;
        q_val <= q2v && q_addr[15:8] == 8'h00;
        f_empty_r <= f_empty;
        wacc_d <= wr_valid && wr_ready;
        wr_ready_r <= (f_wp - f_rp) <= 10'd510;
        if (rst) begin qc <= '0; q_gain <= '0; q_gen <= 1'b0; q_val <= 1'b0; wacc_d <= 1'b0; wr_ready_r <= 1'b0; end
    end

    always_comb begin
        v_we = w1_v;  v_waddr = w1_slot;  v_wdata = w1_val;
        if (q_val) begin
            v_we = 1'b1;  v_waddr = qa[7:0];  v_wdata = qd[31:0];
        end
        fa_we = q_valid && qa[15:14] == 2'b01;
        fa_waddr = qa[13:0];
        fa_wdata = qd[31:0];
    end

    always_ff @(posedge clk) begin
        if (q_valid && qa[15:12] == 4'h1) begin
            case (qa[11:10])
                2'd0: w0_ram[qa[9:0]] <= qd[35:0];
                2'd1: w1_ram[qa[9:0]] <= qd[35:0];
                default: in_ram[qa[9:0]] <= qd[16:0];
            endcase
        end
    end

    always_ff @(posedge clk) begin
        frame_done <= 1'b0;

        q1v <= pop;
        q2v <= q1v;
        q_valid <= q2v;
        if (pop) f_rp <= f_rp + 1;
        sleft_z <= sleft == 0;
        sleft_m1 <= sleft - 1;
        ic_m1 <= ic_frames - 1;
        op_m1 <= op_frames - 1;
        go <= start;
        mx_upd <= 1'b0;
        if (mx_upd && last_clocks > max_clocks) max_clocks <= last_clocks;
        end_r <= !f0v && !f1v && !hv && fa >= pc_cur && n_iss == n_ret && !issue_last && !p1_v && !p2_v && !p3_v && !p4_v && !p5_v;
        if (wr_valid && wr_ready)
            f_wp <= f_wp + 1;

        // apply a queued write
        if (qc[0]) begin requested <= qd[1:0]; seq <= 2'd0; end
        if (qc[1]) ic_frames <= qd[31:0];
        if (qc[2]) op_frames <= qd[31:0];
        if (qc[3]) begin seq <= qd[1:0]; sphase <= M_IC; sleft <= ic_frames; end
        if (qc[4]) begin period <= qd[31:0]; period_m1 <= qd[31:0] - 1; tcount <= qd[31:0] - 1; due <= 1'b0; end
        if (qc[5]) steps <= steps + qd[31:0];
        if (qc[6]) begin bank <= qd[0]; overload <= '0; pvalid <= '0; any_ovl <= 1'b0; end
        if (qc[7]) begin
            for (int u = 0; u < 16; u++) if (qd[u]) istate[u] <= '0;
            for (int u = 0; u < 4; u++) if (qd[16 + u]) phase[u] <= '0;
        end
        if (qc[8]) pair_count[0] <= qd[9:0];
        if (qc[9]) pair_count[1] <= qd[9:0];
        for (int k = 0; k < 32; k++) if (q_gain[k]) gain[k / 16][k % 16] <= qd[43:0];
        if (q_gen)
            case (qa[1:0])
                2'd0: gstep[qa[4]][qa[3:2]] <= qd[47:0];
                2'd1: gamp[qa[4]][qa[3:2]] <= qd[24:0];
                default: gwave[qa[4]][qa[3:2]] <= qd[1:0];
            endcase
        pc_cur <= pair_count[bank];

        // the frame clock
        if (period != 0) begin
            if (tcount == 0) begin   // counts period - 1 .. 0
                tcount <= period_m1;
                if (due || go || st != S_IDLE) late <= late + 1;
                due <= 1'b1;
            end else
                tcount <= tcount - 1;
        end

        // fetching pairs
        if (ce && fetching) begin
            f0v <= fa < pc_cur;
            f1v <= f0v;
            hv <= f1v;
            if (fa < pc_cur) fa <= fa + 1;
        end

        // pending results and the writeback reservations
        res <= (res >> 1) | (issue_last ? (20'd1 << (h_t - 1)) : 20'd0);
        if (lo1_v) pending[lo1_slot] <= 1'b1;          // the clock after the issue (see the lookups)
        if (w1_v) pending[w1_slot] <= 1'b0;            // with the value written
        if (w2_v && w2_ovl) begin
            overload[w2_slot] <= 1'b1;
            any_ovl <= 1'b1;
        end
        if (w4_v && w4_upd) pvalid[w4_slot] <= 1'b1;
        if (issue_last) n_iss <= n_iss + 1;
        if (w4_v) n_ret <= n_ret + 1;
        for (int u = 0; u < 16; u++) if (in_we9[u]) istate[u] <= in_new;

        case (st)
            S_IDLE:
                if (go) begin
                    if (period == 0) steps <= steps - 1;
                    else due <= 1'b0;
                    nm_r <= nm;  n_seq_r <= n_seq;  n_phase_r <= n_phase;  n_req_r <= n_req;  n_left_r <= n_left;
                    st <= S_PREP;
                end
            S_PREP: begin
                    rs_f <= nm_r == M_OP && last_mode != M_OP && last_mode != M_HOLD;   // a run starts
                    fmode <= nm_r;
                    seq <= n_seq_r;  sphase <= n_phase_r;  sleft <= n_left_r;  requested <= n_req_r;
                    if (nm_r == M_OP && last_mode != M_OP && last_mode != M_HOLD) begin
                        overload <= '0;  pvalid <= '0;  any_ovl <= 1'b0;  run_frames <= '0;
                    end
                    last_mode <= nm_r;
                    for (int u = 0; u < 4; u++)
                        if (nm_r == M_IC) phase[u] <= '0;
                        else if (nm_r == M_OP) phase[u] <= phase[u] + gstep[bank][u];
                    fa <= '0;  f0v <= 1'b0;  f1v <= 1'b0;  hv <= 1'b0;  fetching <= 1'b1;
                    fclk <= 32'd2;       // the go clock and this one
                    end_r <= 1'b0;
                    st <= S_RUN;
            end
            S_RUN: begin
                fclk <= fclk + 1;
                if (end_r) st <= S_END;
            end
            default: begin   // S_END
                fetching <= 1'b0;
                frames <= frames + 1;
                if (fmode == M_OP) run_frames <= run_frames + 1;
                last_clocks <= fclk + 1;
                mx_upd <= 1'b1;
                frame_done <= 1'b1;
                st <= S_IDLE;
            end
        endcase

        if (rst) begin
            st <= S_IDLE;  f_wp <= '0;  f_rp <= '0;  q_valid <= 1'b0;  q1v <= 1'b0;  q2v <= 1'b0;  go <= 1'b0;  mx_upd <= 1'b0;
            bank <= 1'b0;  pair_count[0] <= '0;  pair_count[1] <= '0;
            period <= '0;  tcount <= '0;  due <= 1'b0;  steps <= '0;  late <= '0;
            frames <= '0;  run_frames <= '0;  last_clocks <= '0;  max_clocks <= '0;
            fmode <= M_IC;  last_mode <= M_IC;  requested <= M_IC;  seq <= 2'd0;
            sphase <= M_IC;  sleft <= '0;  ic_frames <= 32'd1;  op_frames <= 32'd1;
            any_ovl <= 1'b0;  pending <= '0;  overload <= '0;  pvalid <= '0;
            res <= '0;  n_iss <= '0;  n_ret <= '0;  fetching <= 1'b0;  f0v <= 1'b0;  f1v <= 1'b0;  hv <= 1'b0;  fa <= '0;
            for (int u = 0; u < 16; u++) istate[u] <= '0;
            for (int u = 0; u < 4; u++) phase[u] <= '0;
        end
    end

    // ---- capture (design 4.6) -------------------------------------------------------------------------
    // After every OP frame, four clocks read the channels' slots from a copy of the value slots; a fifth
    // decides as CaptureModel does: wait for the trigger, then a sample every cap_decim OP frames. The
    // host's queue waits meanwhile, so the samples are the frame's results.
    localparam logic [1:0] C_OFF = 2'd0, C_ARMED = 2'd1, C_RUN = 2'd2, C_DONE = 2'd3;
    logic        cap_rs;                       // the frame started a run, latched for the decision
    logic [31:0] cap_rf;                       // run frames after the frame
    logic [31:0] cap_slots, cap_decim, cap_timeout, cap_trig, cap_phase, cap_waited;
    logic [12:0] cap_len, cap_count;
    logic [1:0]  cap_mode, cap_state;
    logic        cap_to;                       // the timeout started it (mode 3)
    logic [2:0]  cap_c;
    logic signed [31:0] cv [0:3];
    logic signed [31:0] prev_a;
    logic        prev_ok;
    logic        cap_we;
    logic [11:0] cap_wa;
    logic [31:0] cap_wd [0:3];
    logic        cap_op;                       // the frame read was an OP frame: the capture decides
    assign chan_o = {cap_wd[3], cap_wd[2], cap_wd[1], cap_wd[0]};
    (* ram_style = "block" *) logic [31:0] cap_mem0 [0:4095];
    (* ram_style = "block" *) logic [31:0] cap_mem1 [0:4095];
    (* ram_style = "block" *) logic [31:0] cap_mem2 [0:4095];
    (* ram_style = "block" *) logic [31:0] cap_mem3 [0:4095];

    always_ff @(posedge clk) begin
        if (cap_we) begin
            cap_mem0[cap_wa] <= cap_wd[0];
            cap_mem1[cap_wa] <= cap_wd[1];
            cap_mem2[cap_wa] <= cap_wd[2];
            cap_mem3[cap_wa] <= cap_wd[3];
        end
    end

    // the decision's operands, worked out while the channels are read (200 MHz: no wide compare in the
    // clock that decides)
    logic [7:0]  cap_ra;                       // the slot read next
    logic        f_edge, f_to, f_ph0, f_phw, f_dec1, f_last, f_len1;
    logic [31:0] ph_inc, wt_inc;
    logic [12:0] n_inc;
    always_ff @(posedge clk) begin
        logic trig;
        cap_we <= 1'b0;
        // the channels are read after every frame (DAC outputs); the capture decides after OP frames only
        if (frame_done) begin
            cap_act <= 1'b1;
            cap_op <= last_mode == M_OP;
            cap_c <= '0;
            cap_rs <= rs_f;
            cap_rf <= run_frames;
            cap_ra <= cap_slots[7:0];
        end
        if (cap_act) begin
            if (cap_c < 3'd4) begin
                cv[cap_c[1:0]] <= vram3[cap_ra];
                cap_ra <= cap_slots[(cap_c[1:0] + 2'd1) * 8 +: 8];
                cap_c <= cap_c + 1;
            end
            if (cap_c == 3'd1) begin             // cv[0] is in
                f_edge <= prev_ok && prev_a < 0 && cv[0] >= 0;
                f_to   <= cap_timeout != 0 && cap_waited >= cap_timeout;
                f_ph0  <= cap_phase == 0;
                f_phw  <= cap_phase + 1 == cap_decim;
                f_dec1 <= cap_decim == 1;
                f_last <= cap_count + 1 == cap_len;
                f_len1 <= cap_len == 1;
                ph_inc <= cap_phase + 1;
                wt_inc <= cap_waited + 1;
                n_inc  <= cap_count + 1;
            end
            if (cap_c == 3'd4 && cap_op) begin
                // as CaptureModel.AfterFrame: a trigger starts the run with its first sample at once
                case (cap_mode)
                    2'd1:    trig = cap_rs;
                    2'd2:    trig = 1'b1;
                    2'd3:    trig = f_edge || f_to;
                    default: trig = 1'b0;
                endcase
                if (cap_state == C_ARMED && trig) begin
                    cap_trig <= cap_rf;
                    cap_to <= cap_mode == 2'd3 && !f_edge;
                    cap_we <= 1'b1;
                    cap_wa <= '0;
                    cap_count <= 13'd1;
                    cap_state <= f_len1 ? C_DONE : C_RUN;
                    cap_phase <= f_dec1 ? '0 : 32'd1;
                end else if (cap_state == C_ARMED) begin
                    cap_waited <= wt_inc;
                end else if (cap_state == C_RUN) begin
                    if (f_ph0) begin
                        cap_we <= 1'b1;
                        cap_wa <= cap_count[11:0];
                        cap_count <= n_inc;
                        if (f_last) cap_state <= C_DONE;
                    end
                    cap_phase <= f_phw ? '0 : ph_inc;
                end
                prev_a <= cv[0];
                prev_ok <= 1'b1;
            end
            if (cap_c == 3'd4) begin
                for (int c = 0; c < 4; c++) cap_wd[c] <= cv[c];
                cap_act <= 1'b0;
            end
        end
        chan_v_o  <= cap_act && cap_c == 3'd4 && !rst;
        chan_op_o <= cap_op;
        // settings and arming, through the host queue (never while the capture decides)
        if (qc[10]) cap_slots <= qd[31:0];
        if (qc[11]) cap_decim <= qd[31:0];
        if (qc[12]) cap_len <= qd[12:0];
        if (qc[14]) cap_timeout <= qd[31:0];
        if (qc[13]) begin
            cap_mode <= qd[1:0];
            cap_state <= (qd[1:0] == 2'd0) ? C_OFF : C_ARMED;
            cap_count <= '0;
            cap_waited <= '0;
            cap_to <= 1'b0;
        end
        if (rst) begin
            cap_act <= 1'b0;  cap_state <= C_OFF;  cap_mode <= 2'd0;  cap_count <= '0;  prev_ok <= 1'b0;
            cap_slots <= '0;  cap_decim <= 32'd1;  cap_len <= 13'd1;  cap_timeout <= '0;  cap_trig <= '0;
            cap_waited <= '0;  cap_phase <= '0;  cap_to <= 1'b0;
        end
    end

    assign mode_o = last_mode;
    assign ovl_o  = any_ovl;

    // ---- host reads ----------------------------------------------------------------------------------
    logic        r1_v;
    logic [15:0] r1_a;
    logic [31:0] r1_val, r1_peak, r1_ovl;
    logic        r1_pv;
    logic [31:0] r1_cap [0:3];
    logic signed [47:0] r1_ist;
    logic [47:0] r1_ph;
    always_ff @(posedge clk) begin
        r1_v <= rd_en;
        r1_a <= rd_addr;
        r1_val <= vram2[rd_addr[7:0]];
        r1_peak <= peak_host[rd_addr[7:0]];
        r1_pv <= pvalid[rd_addr[7:0]];
        r1_cap[0] <= cap_mem0[rd_addr[11:0]];
        r1_cap[1] <= cap_mem1[rd_addr[11:0]];
        r1_cap[2] <= cap_mem2[rd_addr[11:0]];
        r1_cap[3] <= cap_mem3[rd_addr[11:0]];
        r1_ovl <= overload[rd_addr[2:0] * 32 +: 32];
        r1_ist <= istate[rd_addr[3:0]];
        r1_ph <= phase[rd_addr[1:0]];
        rd_valid <= r1_v;
        casez (r1_a)
            16'h00??: rd_data <= 64'(signed'(r1_val));
            16'h01??: rd_data <= r1_pv ? 64'(r1_peak) : 64'd0;
            16'h020?: rd_data <= 64'(r1_ovl);
            16'h0300: rd_data <= 64'({idle, bank, any_ovl, last_mode});
            16'h0301: rd_data <= 64'(frames);
            16'h0302: rd_data <= 64'(run_frames);
            16'h0303: rd_data <= 64'(last_clocks);
            16'h0304: rd_data <= 64'(max_clocks);
            16'h0305: rd_data <= 64'(late);
            16'h0306: rd_data <= 64'({cap_to, cap_state, 3'b000, cap_count});
            16'h0307: rd_data <= 64'(cap_trig);
            16'b10??_????_????_????: rd_data <= 64'(signed'(r1_cap[r1_a[13:12]]));
            16'h031?: rd_data <= 64'(r1_ist);
            16'h032?: rd_data <= 64'(r1_ph);
            default:  rd_data <= '0;
        endcase
        if (rst) begin r1_v <= 1'b0; rd_valid <= 1'b0; end
    end

endmodule
