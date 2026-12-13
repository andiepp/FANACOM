// FANACOM - the serial engine of the entry board (design 4.12, decision D9).
//
// Once per frame the engine works through the active bank's element list in its order, one element
// after the other, with one pipelined multiplier. An element starts when the one before it has written
// its result, so the order is the C# model's and the semi-implicit method (D6) holds without pending
// bits or a scheduler: bit-exact with AnalogComputer.Engine.Engine. Every element takes the same clocks
// in every mode (SerialImage.FrameClocks):
//
//   summer, scale, comparator  terms + 10      multiplier  terms + 16      function  terms + 19
//   integrator                 terms + 20      generator   22
//
// The host writes through a one-word holding register that is applied only between frames, and reads
// between frames (the RAM read ports are the engine's during a frame). Addresses and formats:
// AnalogComputer.Engine.SerialImage and HardwareImage; the read map is the Arty engine's.
//
// Written for Quartus Prime Lite 18.1 as well as the Vivado simulator: no size or type casts, RAMs and
// multipliers inferred from plain code.
`timescale 1ns / 1ps

module ac_serial (
    input  logic        clk,
    input  logic        rst,
    // host writes (held, applied between frames)
    input  logic        wr_valid,
    output logic        wr_ready,
    input  logic [15:0] wr_addr,
    input  logic [63:0] wr_data,
    // host reads: rd_data two clocks after rd_en between frames, later during one (rd_valid)
    input  logic        rd_en,
    input  logic [15:0] rd_addr,
    output logic        rd_valid,
    output logic [63:0] rd_data,
    // status
    output logic        idle,        // no frame running, nothing held, no frames left to step
    output logic        frame_done,  // one clock at the end of every frame
    output logic [1:0]  mode_o,      // mode of the last frame: 0 IC, 1 OP, 2 HOLD
    output logic        ovl_o,       // an overload since the run started
    output logic [127:0] chan_o,     // the capture's four channels after every frame, A in [31:0]
    output logic        chan_v_o,    // one clock: chan_o has the values after a frame
    output logic        chan_op_o,   // that frame was an OP frame
    output logic        cmp_v_o,     // a comparator decided: its output slot and whether its control was >= 0
    output logic [7:0]  cmp_slot_o,
    output logic        cmp_dec_o,
    output logic        slot_we_o,   // a value slot was written (result or host), a clock later
    output logic [7:0]  slot_addr_o,
    output logic [31:0] slot_val_o
);

    // ---- formats (design 4.4) -------------------------------------------------------------------
    localparam logic signed [63:0] ONE    = 64'sd1 <<< 30;               // 1 machine unit, Q2.30
    localparam logic signed [63:0] LIM    = ONE + (ONE >>> 2);           // outputs limited at 1.25
    localparam logic signed [63:0] NONE   = -ONE;
    localparam logic signed [63:0] NLIM   = -LIM;
    localparam logic signed [63:0] ST_ONE = 64'sd1 <<< 46;               // state, Q2.46
    localparam logic signed [63:0] ST_LIM = ST_ONE + (ST_ONE >>> 2);
    localparam logic signed [63:0] NST_ONE = -ST_ONE;
    localparam logic signed [63:0] NST_LIM = -ST_LIM;
    localparam logic signed [43:0] LIM44  = 44'sh0_5000_0000;           // the same at the widths they are used
    localparam logic signed [43:0] NLIM44 = -LIM44;

    localparam logic [1:0] M_IC = 2'd0, M_OP = 2'd1, M_HOLD = 2'd2;
    localparam logic [2:0] K_SUM = 3'd0, K_INT = 3'd1, K_MUL = 3'd2, K_FUN = 3'd3,
                           K_CMP = 3'd4, K_SCL = 3'd5, K_GEN = 3'd6;

    // the multiplier's result shifts (rounded): 20 terms and amplitude, 21 function, 22 sine, 30 multiplier
    localparam logic [1:0] SH20 = 2'd0, SH21 = 2'd1, SH22 = 2'd2, SH30 = 2'd3;

    function automatic logic signed [31:0] lim32(input logic signed [43:0] x);   // clamp at +-1.25 MU
        if (x > LIM) return LIM[31:0];
        if (x < NLIM) return NLIM[31:0];
        return x[31:0];
    endfunction

    function automatic logic signed [31:0] one32(input logic signed [43:0] x);   // clamp at +-1 MU
        if (x > ONE) return ONE[31:0];
        if (x < NONE) return NONE[31:0];
        return x[31:0];
    endfunction

    // ---- state ---------------------------------------------------------------------------------
    typedef enum logic [1:0] { S_IDLE, S_PREP, S_RUN, S_END } state_t;
    typedef enum logic [1:0] { X_DEC, X_ELEM, X_DRAIN } xstate_t;
    state_t      st;
    xstate_t     xs;
    logic        bank;
    logic [6:0]  elem_count [0:1];
    logic [6:0]  ecount;                       // elements of the frame's bank
    logic [31:0] period, period_m1, tcount, steps, late, frames, run_frames, fclk, last_clocks, max_clocks;
    logic        due, go, mx_upd;
    logic [1:0]  fmode, last_mode, requested;
    logic [1:0]  seq, sphase;
    logic [31:0] sleft, ic_frames, op_frames, sleft_m1, ic_m1, op_m1;
    logic        sleft_z;
    logic [1:0]  nm_r, n_seq_r, n_phase_r, n_req_r;
    logic [31:0] n_left_r;
    logic        any_ovl, cap_act, rs_f;
    logic [1:0]  dcnt;                         // the drain: W1 .. W3 of the last element, the same clocks in every mode
    logic [127:0] overload, pvalid;
    logic [7:0]  zst;                          // integrator states cleared (read as 0 until written)
    logic [1:0]  zph;                          // generator phases cleared

    // ---- host writes: one word held, applied between frames -----------------------------------
    logic        hold_v, q_valid, can_apply;
    logic [15:0] hold_a, qa;
    logic [63:0] hold_d, qd;
    logic        rq_v;                          // a host read waits for the frame's end
    logic [15:0] rq_a;
    logic        host_busy, start;
    assign wr_ready  = !hold_v;
    assign host_busy = hold_v || q_valid || rq_v;
    assign can_apply = hold_v && st == S_IDLE && !go && !cap_act && !frame_done;

    always_ff @(posedge clk) begin
        q_valid <= 1'b0;
        if (wr_valid && !hold_v) begin
            hold_v <= 1'b1;  hold_a <= wr_addr;  hold_d <= wr_data;
        end
        if (can_apply) begin
            q_valid <= 1'b1;  qa <= hold_a;  qd <= hold_d;  hold_v <= 1'b0;
        end
        if (rst) begin hold_v <= 1'b0; q_valid <= 1'b0; end
    end

    // what the applied write is (decoded from registers)
    logic q_ctl, q_val, q_gain, q_gen, q_elem, q_term, q_fun;
    assign q_ctl  = q_valid && qa[15:4] == 12'h010;                       // 0x0100 .. 0x010F
    assign q_val  = q_valid && qa[15:7] == 9'd0;                          // slots 0 .. 127
    assign q_gain = q_valid && qa[15:5] == 11'h010 && !qa[3];             // 0x0200 + bank*16 + unit (0 .. 7)
    assign q_gen  = q_valid && qa[15:5] == 11'h012 && !qa[3];             // 0x0240 + bank*16 + g*4 + field
    assign q_elem = q_valid && qa[15:11] == 5'b00010 && qa[10:9] == 2'd0 && qa[7:6] == 2'd0;
    assign q_term = q_valid && qa[15:11] == 5'b00011 && qa[10:9] == 2'd0;
    assign q_fun  = q_valid && qa[15:14] == 2'b01 && qa[13:12] == 2'd0;   // one bank: 0x4000 + fn*0x800 + point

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

    assign start = st == S_IDLE && !go && !host_busy && !cap_act && !frame_done && (period == 0 ? steps != 0 : due);

    logic idle_c;
    assign idle_c = st == S_IDLE && !host_busy && !go && !mx_upd && !frame_done && !cap_act && (period != 0 || steps == 0);
    always_ff @(posedge clk) idle <= idle_c && !rst;

    // ---- memories --------------------------------------------------------------------------------
    // No RAM is read at an address written in the same clock (the next element reads a result a clock
    // after it is written, the host and the capture between frames): no read-during-write logic.
    (* ramstyle = "no_rw_check" *) logic [26:0] elem_ram [0:127];   // {bank, element}: see SerialImage.ElementWord
    (* ramstyle = "no_rw_check" *) logic [31:0] term_ram [0:511];   // {bank, term}: [24:0] coefficient, [31:25] slot
    (* ramstyle = "no_rw_check" *) logic [31:0] val_ram  [0:127];   // value slots
    (* ramstyle = "no_rw_check" *) logic [31:0] peak_ram [0:127];   // |y| of the run (valid with pvalid)
    (* ramstyle = "no_rw_check" *) logic [47:0] unit_ram [0:63];    // states, gains, phases, generator settings (below)
    (* ramstyle = "no_rw_check" *) logic [31:0] fe_ram   [0:1023];  // function points 0, 2, .. 1022 of tables 0 and 1
    (* ramstyle = "no_rw_check" *) logic [31:0] fo_ram   [0:1023];  // points 1, 3, .. 1023
    logic [31:0] f_last   [0:1];               // point 1024
    logic [31:0] se_rom   [0:511];             // the sine: points 0, 2, .. 1022
    logic [31:0] so_rom   [0:511];             // points 1, 3, .. 1023 (point 1024 is point 0)

    // unit memory: 0..7 states, 16 + bank*8 + u gains, 32 + g phases, 36 + bank*2 + g phase steps,
    // 40 + bank*2 + g amplitudes, 44 + bank*2 + g waveforms

    `include "ac_sine_table.svh"
    initial begin
        for (int k = 0; k < 512; k++) begin
            se_rom[k] = SINE[2 * k];
            so_rom[k] = SINE[2 * k + 1];
        end
    end

    // ---- the element and its terms -------------------------------------------------------------------
    logic [5:0]  ei;                          // the element whose word elem_q holds (a clock later)
    logic [26:0] elem_q;
    logic        dec;                         // this clock decodes the element in elem_q
    logic [6:0]  e_out;
    logic [2:0]  e_kind, e_n, e_split, e_unit;
    logic [5:0]  ec, e_aec, e_durm1;          // clock of the element; the clock its terms are summed; its last clock
    logic [5:0]  tcu;                         // clocks after the terms (the tail)
    assign dec = st == S_RUN && xs == X_DEC;
    assign tcu = ec - e_aec;

    always_ff @(posedge clk)
        elem_q <= elem_ram[{bank, ei}];

    // term issue: term k is read at DEC + k, its value at DEC + k + 1
    logic [7:0]  ta, t_addr;
    logic [2:0]  tk, t_k;
    logic        tissue, t_go;
    logic [31:0] tq;
    logic        t1_v, t2_v;
    logic [2:0]  t1_k, t2_k;
    logic [24:0] c2;
    always_comb begin
        if (dec) begin
            t_addr = elem_q[17:10];  t_go = elem_q[20:18] != 3'd0;  t_k = 3'd0;
        end else begin
            t_addr = ta;  t_go = tissue;  t_k = tk;
        end
    end

    always_ff @(posedge clk) begin
        tq <= term_ram[{bank, t_addr}];
        t1_v <= t_go;  t1_k <= t_k;
        t2_v <= t1_v;  t2_k <= t1_k;
        c2 <= tq[24:0];
        if (dec) begin
            ta <= elem_q[17:10] + 8'd1;
            tk <= 3'd1;
            tissue <= elem_q[20:18] > 3'd1;
        end else if (tissue) begin
            ta <= ta + 8'd1;
            tk <= tk + 3'd1;
            tissue <= (tk + 3'd1) < e_n;
        end
        if (rst) begin tissue <= 1'b0; t1_v <= 1'b0; t2_v <= 1'b0; end
    end

    // ---- RAM read ports: the engine during a frame, the capture after it, the host otherwise ----------
    logic        host_ok, h_go;
    logic [15:0] h_addr;
    logic [6:0]  cap_raddr;
    logic [6:0]  v_raddr, p_raddr;
    logic [5:0]  u_raddr, u_eaddr;
    logic [31:0] vq, pq;
    logic [47:0] uq;
    logic        w1_v;
    logic [6:0]  w1_slot;
    // values, peaks, states and phases are in RAMs the engine reads during a frame; the rest is not
    logic        rd_port;
    assign rd_port = rd_addr[15:9] == 7'd0 || rd_addr[15:4] == 12'h031 || rd_addr[15:4] == 12'h032;
    assign host_ok = st == S_IDLE && !cap_act && !frame_done;
    assign h_go    = (rd_en && (!rd_port || host_ok)) || (rq_v && host_ok);
    assign h_addr  = rq_v ? rq_a : rd_addr;
    assign v_raddr = cap_act ? cap_raddr : st == S_RUN ? tq[31:25] : h_addr[6:0];
    assign p_raddr = st == S_RUN ? w1_slot : h_addr[6:0];
    assign u_raddr = st == S_RUN ? u_eaddr : h_addr[5] ? {5'b10000, h_addr[0]} : {3'b000, h_addr[2:0]};

    always_ff @(posedge clk) begin
        vq <= val_ram[v_raddr];
        pq <= peak_ram[p_raddr];
        uq <= unit_ram[u_raddr];
    end

    // ---- the multiplier and its rounding ---------------------------------------------------------------
    logic signed [45:0] m_a;
    logic signed [33:0] m_b;
    logic [1:0]  m_sh;
    logic        m_term;
    logic signed [79:0] p;
    logic [1:0]  ms [1:5];
    logic        mt [1:5];
    logic [2:0]  mk [1:5];

    ac_mul46x34 mul (.clk(clk), .a(m_a), .b(m_b), .p(p));

    logic signed [47:0] pr;                   // the product rounded: (p + 2^(s-1)) >> s
    logic        pr_t;
    logic [2:0]  pr_k;
    logic signed [47:0] p_s20, p_s21, p_s22, p_s30;
    assign p_s20 = p >>> 20;
    assign p_s21 = p >>> 21;
    assign p_s22 = p >>> 22;
    assign p_s30 = p >>> 30;

    always_ff @(posedge clk) begin
        ms[1] <= m_sh;  mt[1] <= m_term;  mk[1] <= t2_k;
        for (int k = 2; k <= 5; k++) begin
            ms[k] <= ms[k-1];  mt[k] <= mt[k-1];  mk[k] <= mk[k-1];
        end
        case (ms[5])
            SH20:    pr <= p_s20 + $signed({1'b0, p[19]});
            SH21:    pr <= p_s21 + $signed({1'b0, p[20]});
            SH22:    pr <= p_s22 + $signed({1'b0, p[21]});
            default: pr <= p_s30 + $signed({1'b0, p[29]});
        endcase
        pr_t <= mt[5];  pr_k <= mk[5];
        if (rst) begin
            for (int k = 1; k <= 5; k++) mt[k] <= 1'b0;
            pr_t <= 1'b0;
        end
    end

    // ---- the element's registers --------------------------------------------------------------------
    logic signed [41:0] sum;                  // the terms summed (by kind and mode)
    logic signed [37:0] ta0, tb1;             // the first two terms on their own
    logic signed [31:0] vq_s;
    logic signed [24:0] c2_s;
    assign vq_s = vq;
    assign c2_s = c2;

    logic        inc_term;
    assign inc_term = (e_kind == K_INT && fmode == M_IC) ? (pr_k < e_split) : (pr_k >= e_split);

    // function generator
    logic signed [31:0] fx;
    logic [31:0] fu;
    logic [9:0]  fidx;
    logic [10:0] fidx1;
    logic [21:0] ffrac, ffrac_r;
    logic        fpar_r, flast_r;
    logic [31:0] feq, foq;
    logic signed [32:0] d_r;                  // y1 - y0 (function or sine)
    logic signed [31:0] y0_r;
    assign fu    = fx + ONE[31:0];            // x + 1: 0 .. 2^31
    assign fidx  = fu[31] ? 10'd1023 : fu[30:21];
    assign ffrac = fu[31] ? 22'h200000 : {1'b0, fu[20:0]};
    assign fidx1 = {1'b0, fidx} + 11'd1;

    // integrator
    logic [43:0] g_r;                         // the gain, k0 h 2^50
    logic signed [47:0] st_r;                 // the state
    logic signed [65:0] pl_r;                 // sum x gain[21:0]
    logic signed [67:0] x_r;                  // sum x gain >> 22
    logic signed [55:0] inc_r;                // (sum x gain + 2^33) >> 34
    logic signed [59:0] s_r, s2_r;
    logic        s_hi, s_lo, s_ovs;
    logic signed [47:0] ns;                   // the new state
    logic signed [43:0] s_out;

    // generator
    logic [47:0] ph_r, step_r, np_r;
    logic signed [24:0] amp_r;
    logic [1:0]  wave_r;
    logic [21:0] gfrac_r;
    logic        gpar_r;
    logic [31:0] seq_q, soq_q;
    logic signed [32:0] w_r;
    logic [10:0] gidx1;
    assign gidx1 = {1'b0, np_r[47:38]} + 11'd1;

    // writeback request
    logic        set_v, set_ovs;
    logic [6:0]  set_slot;
    logic signed [43:0] set_raw;

    // RAM reads of the tail: the function table and the sine
    always_ff @(posedge clk) begin
        feq <= fe_ram[{e_unit[0], fidx1[9:1]}];
        foq <= fo_ram[{e_unit[0], fidx[9:1]}];
        seq_q <= se_rom[gidx1[9:1]];
        soq_q <= so_rom[np_r[47:39]];
    end

    // the multiplier's operands
    always_comb begin
        m_a = '0;  m_b = '0;  m_sh = SH20;  m_term = 1'b0;
        if (t2_v) begin
            m_a = vq_s;  m_b = c2_s;  m_term = 1'b1;                       // a term: value x coefficient
        end else if (e_kind == K_MUL && tcu == 6'd0) begin
            m_a = lim32(ta0);  m_b = lim32(tb1);  m_sh = SH30;
        end else if (e_kind == K_FUN && tcu == 6'd3) begin
            m_a = d_r;  m_b = $signed({1'b0, ffrac_r});  m_sh = SH21;
        end else if (e_kind == K_INT && tcu == 6'd0) begin
            m_a = sum;  m_b = $signed({1'b0, g_r[21:0]});
        end else if (e_kind == K_INT && tcu == 6'd1) begin
            m_a = sum;  m_b = $signed({1'b0, g_r[43:22]});
        end else if (e_kind == K_GEN && ec == 6'd7) begin
            m_a = d_r;  m_b = $signed({1'b0, gfrac_r});  m_sh = SH22;
        end else if (e_kind == K_GEN && ec == 6'd14) begin
            m_a = w_r;  m_b = amp_r;  m_sh = SH20;
        end
    end

    // engine reads and writes of the unit memory
    logic        u_ewe;
    logic [5:0]  u_ewa;
    logic [47:0] u_ewd;
    always_comb begin
        u_eaddr = '0;
        if (dec)
            u_eaddr = elem_q[9:7] == K_INT ? {2'b01, bank, elem_q[26:24]} : {5'b10000, elem_q[24]};
        else if (e_kind == K_INT)
            u_eaddr = {3'b000, e_unit};
        else if (ec == 6'd1)
            u_eaddr = {4'b1001, bank, e_unit[0]};
        else if (ec == 6'd2)
            u_eaddr = {4'b1010, bank, e_unit[0]};
        else
            u_eaddr = {4'b1011, bank, e_unit[0]};
    end

    assign s_out = s_hi ? NLIM44 : s_lo ? LIM44 : -((s2_r >>> 16) + $signed({1'b0, s2_r[15]}));
    assign ns    = s_hi ? ST_LIM[47:0] : s_lo ? NST_LIM[47:0] : s2_r[47:0];

    always_comb begin
        u_ewe = 1'b0;  u_ewa = '0;  u_ewd = '0;
        if (st == S_RUN && xs == X_ELEM && e_kind == K_INT && tcu == 6'd10 && fmode != M_HOLD) begin
            u_ewe = 1'b1;  u_ewa = {3'b000, e_unit};  u_ewd = ns;
        end else if (st == S_RUN && xs == X_ELEM && e_kind == K_GEN && ec == 6'd5) begin
            u_ewe = 1'b1;  u_ewa = {5'b10000, e_unit[0]};  u_ewd = np_r;
        end
    end

    always_ff @(posedge clk) begin
        set_v <= 1'b0;
        cmp_v_o <= 1'b0;

        // terms: summed as they come
        if (dec) begin
            sum <= '0;
        end else if (pr_t) begin
            if (inc_term) sum <= sum + pr;
            if (pr_k == 3'd0) ta0 <= pr[37:0];
            if (pr_k == 3'd1) tb1 <= pr[37:0];
        end

        if (dec) begin
            e_out   <= elem_q[6:0];
            e_kind  <= elem_q[9:7];
            e_n     <= elem_q[20:18];
            e_split <= elem_q[23:21];
            e_unit  <= elem_q[26:24];
            e_aec   <= {3'b000, elem_q[20:18]} + 6'd8;
            case (elem_q[9:7])
                K_MUL:   e_durm1 <= {3'b000, elem_q[20:18]} + 6'd15;
                K_FUN:   e_durm1 <= {3'b000, elem_q[20:18]} + 6'd18;
                K_INT:   e_durm1 <= {3'b000, elem_q[20:18]} + 6'd19;
                K_GEN:   e_durm1 <= {3'b000, elem_q[20:18]} + 6'd21;
                default: e_durm1 <= {3'b000, elem_q[20:18]} + 6'd9;
            endcase
            ec <= 6'd1;
        end else
            ec <= ec + 6'd1;

        // the tail, by kind
        if (st == S_RUN && xs == X_ELEM) begin
            case (e_kind)
                K_SUM, K_SCL, K_CMP:
                    if (tcu == 6'd0) begin
                        set_v <= 1'b1;  set_slot <= e_out;  set_ovs <= 1'b0;
                        if (e_kind == K_SUM)      set_raw <= -sum;
                        else if (e_kind == K_SCL) set_raw <= ta0;
                        else                      set_raw <= (sum >= 0) ? ta0 : tb1;
                        cmp_v_o <= e_kind == K_CMP;
                        cmp_slot_o <= {1'b0, e_out};
                        cmp_dec_o <= sum >= 0;
                    end
                K_MUL:
                    if (tcu == 6'd6) begin
                        set_v <= 1'b1;  set_slot <= e_out;  set_ovs <= 1'b0;  set_raw <= pr;
                    end
                K_FUN: begin
                    if (tcu == 6'd0) fx <= one32(ta0);
                    if (tcu == 6'd1) begin
                        ffrac_r <= ffrac;  fpar_r <= fidx[0];  flast_r <= fidx1[10];
                    end
                    if (tcu == 6'd2) begin                      // the two points of the interval
                        if (fpar_r) begin
                            y0_r <= foq;
                            d_r  <= $signed({flast_r ? f_last[e_unit[0]][31] : feq[31], flast_r ? f_last[e_unit[0]] : feq})
                                    - $signed({foq[31], foq});
                        end else begin
                            y0_r <= feq;
                            d_r  <= $signed({foq[31], foq}) - $signed({feq[31], feq});
                        end
                    end
                    if (tcu == 6'd9) begin
                        set_v <= 1'b1;  set_slot <= e_out;  set_ovs <= 1'b0;  set_raw <= y0_r + pr;
                    end
                end
                K_INT: begin
                    if (ec == 6'd1) g_r <= uq[43:0];
                    if (ec == 6'd2) st_r <= zst[e_unit] ? 48'sd0 : $signed(uq);
                    if (tcu == 6'd5) pl_r <= p[65:0];
                    if (tcu == 6'd6) x_r <= p + (pl_r >>> 22);
                    if (tcu == 6'd7) inc_r <= (x_r >>> 12) + $signed({1'b0, x_r[11]});
                    if (tcu == 6'd8) s_r <= (fmode == M_IC) ? (sum <<< 16) : st_r + inc_r;
                    if (tcu == 6'd9) begin
                        s_hi  <= s_r > ST_LIM;
                        s_lo  <= s_r < NST_LIM;
                        s_ovs <= s_r > ST_ONE || s_r < NST_ONE;
                        s2_r  <= s_r;
                    end
                    if (tcu == 6'd10) begin
                        set_v <= fmode != M_HOLD;  set_slot <= e_out;  set_ovs <= s_ovs;  set_raw <= s_out;
                    end
                end
                K_GEN: begin
                    if (ec == 6'd1) ph_r <= zph[e_unit[0]] ? 48'd0 : uq;
                    if (ec == 6'd2) step_r <= uq;
                    if (ec == 6'd3) amp_r <= uq[24:0];
                    if (ec == 6'd4) begin
                        wave_r <= uq[1:0];
                        np_r <= fmode == M_IC ? 48'd0 : fmode == M_OP ? ph_r + step_r : ph_r;
                    end
                    if (ec == 6'd5) begin
                        gfrac_r <= np_r[37:16];  gpar_r <= np_r[38];
                    end
                    if (ec == 6'd6) begin
                        if (gpar_r) begin
                            y0_r <= soq_q;
                            d_r  <= $signed({seq_q[31], seq_q}) - $signed({soq_q[31], soq_q});
                        end else begin
                            y0_r <= seq_q;
                            d_r  <= $signed({soq_q[31], soq_q}) - $signed({seq_q[31], seq_q});
                        end
                    end
                    if (ec == 6'd13)
                        case (wave_r)
                            2'd0:    w_r <= y0_r + pr;                                       // sine
                            2'd1:    w_r <= $signed({2'b00, np_r[47:17]}) - ONE;             // ramp
                            default: w_r <= np_r[47] ? NONE[32:0] : ONE[32:0];              // square
                        endcase
                    if (ec == 6'd20) begin
                        set_v <= 1'b1;  set_slot <= e_out;  set_ovs <= 1'b0;  set_raw <= pr;
                    end
                end
                default: ;
            endcase
        end
        if (rst) begin set_v <= 1'b0; cmp_v_o <= 1'b0; end
    end

    // ---- writeback: W1 limited value and overload (the slot written), W2 the peak compared, W3 written -----
    logic        w1_ovl, w2_v, w3_v, w3_upd;
    logic signed [31:0] w1_val;
    logic [6:0]  w2_slot, w3_slot;
    logic [31:0] w2_abs, w3_abs;
    always_ff @(posedge clk) begin
        w1_v <= set_v;
        w1_slot <= set_slot;
        w1_val <= lim32(set_raw);
        w1_ovl <= set_ovs || set_raw > ONE || set_raw < NONE;
        w2_v <= w1_v;
        w2_slot <= w1_slot;
        w2_abs <= w1_val[31] ? -w1_val : w1_val;
        w3_v <= w2_v;
        w3_slot <= w2_slot;
        w3_abs <= w2_abs;
        w3_upd <= !pvalid[w2_slot] || w2_abs > pq;
        if (rst) begin w1_v <= 1'b0; w2_v <= 1'b0; w3_v <= 1'b0; end
    end

    // value slots: written by the writeback or the host
    logic        v_we;
    logic [6:0]  v_waddr;
    logic [31:0] v_wdata;
    always_comb begin
        v_we = w1_v;  v_waddr = w1_slot;  v_wdata = w1_val;
        if (q_val) begin
            v_we = 1'b1;  v_waddr = qa[6:0];  v_wdata = qd[31:0];
        end
    end
    always_ff @(posedge clk) begin
        if (v_we) val_ram[v_waddr] <= v_wdata;
        slot_we_o   <= v_we && !rst;
        slot_addr_o <= {1'b0, v_waddr};
        slot_val_o  <= v_wdata;
    end

    always_ff @(posedge clk)
        if (w3_v && w3_upd) peak_ram[w3_slot] <= w3_abs;

    // table words, function points, unit memory: the host (and the engine's states and phases)
    always_ff @(posedge clk) begin
        if (q_elem) elem_ram[{qa[8], qa[5:0]}] <= qd[26:0];
        if (q_term) term_ram[{qa[8], qa[7:0]}] <= qd[31:0];
    end
    always_ff @(posedge clk) begin
        if (q_fun && !qa[10] && !qa[0]) fe_ram[{qa[11], qa[9:1]}] <= qd[31:0];
        if (q_fun && !qa[10] && qa[0])  fo_ram[{qa[11], qa[9:1]}] <= qd[31:0];
        if (q_fun && qa[10])            f_last[qa[11]] <= qd[31:0];
    end

    logic        u_we;
    logic [5:0]  u_wa;
    logic [47:0] u_wd;
    always_comb begin
        u_we = u_ewe;  u_wa = u_ewa;  u_wd = u_ewd;
        if (q_gain) begin
            u_we = 1'b1;  u_wa = {2'b01, qa[4], qa[2:0]};  u_wd = {4'd0, qd[43:0]};
        end else if (q_gen) begin
            u_we = qa[1:0] != 2'd3;
            u_wa = {2'b10, qa[1:0] == 2'd0 ? 2'b01 : qa[1:0] == 2'd1 ? 2'b10 : 2'b11, qa[4], qa[2]};
            u_wd = qd[47:0];
        end
    end
    always_ff @(posedge clk)
        if (u_we) unit_ram[u_wa] <= u_wd;

    // ---- frames and bookkeeping ------------------------------------------------------------------------
    always_ff @(posedge clk) begin
        frame_done <= 1'b0;
        sleft_z <= sleft == 0;
        sleft_m1 <= sleft - 1;
        ic_m1 <= ic_frames - 1;
        op_m1 <= op_frames - 1;
        go <= start;
        mx_upd <= 1'b0;
        if (mx_upd && last_clocks > max_clocks) max_clocks <= last_clocks;

        // apply a held write
        if (q_ctl)
            case (qa[3:0])
                4'h0: begin requested <= qd[1:0]; seq <= 2'd0; end
                4'h1: ic_frames <= qd[31:0];
                4'h2: op_frames <= qd[31:0];
                4'h3: begin seq <= qd[1:0]; sphase <= M_IC; sleft <= ic_frames; end
                4'h4: begin period <= qd[31:0]; period_m1 <= qd[31:0] - 1; tcount <= qd[31:0] - 1; due <= 1'b0; end
                4'h5: steps <= steps + qd[31:0];
                4'h6: begin bank <= qd[0]; overload <= '0; pvalid <= '0; any_ovl <= 1'b0; end
                4'h7: begin zst <= zst | qd[7:0]; zph <= zph | qd[17:16]; end
                4'h8: elem_count[0] <= qd[6:0];
                4'h9: elem_count[1] <= qd[6:0];
                default: ;
            endcase

        // the frame clock
        if (period != 0) begin
            if (tcount == 0) begin   // counts period - 1 .. 0
                tcount <= period_m1;
                if (due || go || st != S_IDLE) late <= late + 1;
                due <= 1'b1;
            end else
                tcount <= tcount - 1;
        end

        // results: overload lamps and peaks
        if (w1_v && w1_ovl) begin
            overload[w1_slot] <= 1'b1;
            any_ovl <= 1'b1;
        end
        if (w3_v && w3_upd) pvalid[w3_slot] <= 1'b1;
        if (u_ewe && e_kind == K_INT) zst[e_unit] <= 1'b0;
        if (u_ewe && e_kind == K_GEN) zph[e_unit[0]] <= 1'b0;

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
                    ecount <= elem_count[bank];
                    xs <= elem_count[bank] != 7'd0 ? X_DEC : X_DRAIN;
                    dcnt <= 2'd0;
                    fclk <= 32'd2;       // the go clock and this one
                    st <= S_RUN;
            end
            S_RUN: begin
                fclk <= fclk + 1;
                case (xs)
                    X_DEC: begin
                        ei <= ei + 6'd1;
                        xs <= X_ELEM;
                    end
                    X_ELEM:
                        if (ec == e_durm1)
                            xs <= {1'b0, ei} == ecount ? X_DRAIN : X_DEC;
                    default: begin
                        dcnt <= dcnt + 2'd1;
                        if (dcnt == 2'd2) st <= S_END;
                    end
                endcase
            end
            default: begin   // S_END
                ei <= '0;
                frames <= frames + 1;
                if (fmode == M_OP) run_frames <= run_frames + 1;
                last_clocks <= fclk + 1;
                mx_upd <= 1'b1;
                frame_done <= 1'b1;
                st <= S_IDLE;
            end
        endcase

        if (rst) begin
            st <= S_IDLE;  xs <= X_DEC;  go <= 1'b0;  mx_upd <= 1'b0;  ei <= '0;
            bank <= 1'b0;  elem_count[0] <= '0;  elem_count[1] <= '0;
            period <= '0;  tcount <= '0;  due <= 1'b0;  steps <= '0;  late <= '0;
            frames <= '0;  run_frames <= '0;  last_clocks <= '0;  max_clocks <= '0;
            fmode <= M_IC;  last_mode <= M_IC;  requested <= M_IC;  seq <= 2'd0;
            sphase <= M_IC;  sleft <= '0;  ic_frames <= 32'd1;  op_frames <= 32'd1;
            any_ovl <= 1'b0;  overload <= '0;  pvalid <= '0;  zst <= '0;  zph <= '0;
        end
    end

    // ---- capture (design 4.6), as the Arty's: after every frame four clocks read the channels' slots,
    // a fifth decides as CaptureModel does --------------------------------------------------------------
    localparam logic [1:0] C_OFF = 2'd0, C_ARMED = 2'd1, C_RUN = 2'd2, C_DONE = 2'd3;
    logic        cap_rs;
    logic [31:0] cap_rf;
    logic [31:0] cap_slots, cap_decim, cap_timeout, cap_trig, cap_phase, cap_waited;
    logic [12:0] cap_len, cap_count;
    logic [1:0]  cap_mode, cap_state;
    logic        cap_to;
    logic [2:0]  cap_c;
    logic signed [31:0] cv [0:3];
    logic signed [31:0] prev_a;
    logic        prev_ok;
    logic        cap_we;
    logic [9:0]  cap_wa;
    logic [31:0] cap_wd [0:3];
    logic        cap_op;
    assign chan_o = {cap_wd[3], cap_wd[2], cap_wd[1], cap_wd[0]};
    (* ramstyle = "no_rw_check" *) logic [31:0] cap_mem0 [0:1023];
    (* ramstyle = "no_rw_check" *) logic [31:0] cap_mem1 [0:1023];
    (* ramstyle = "no_rw_check" *) logic [31:0] cap_mem2 [0:1023];
    (* ramstyle = "no_rw_check" *) logic [31:0] cap_mem3 [0:1023];

    always_comb
        case (cap_c[1:0])
            2'd0:    cap_raddr = cap_slots[6:0];
            2'd1:    cap_raddr = cap_slots[14:8];
            2'd2:    cap_raddr = cap_slots[22:16];
            default: cap_raddr = cap_slots[30:24];
        endcase

    always_ff @(posedge clk) begin
        if (cap_we) begin
            cap_mem0[cap_wa] <= cap_wd[0];
            cap_mem1[cap_wa] <= cap_wd[1];
            cap_mem2[cap_wa] <= cap_wd[2];
            cap_mem3[cap_wa] <= cap_wd[3];
        end
    end

    logic        f_edge, f_to, f_ph0, f_phw, f_dec1, f_lastc, f_len1, trig;
    logic [31:0] ph_inc, wt_inc;
    logic [12:0] n_inc;
    always_comb
        case (cap_mode)
            2'd1:    trig = cap_rs;
            2'd2:    trig = 1'b1;
            2'd3:    trig = f_edge || f_to;
            default: trig = 1'b0;
        endcase

    always_ff @(posedge clk) begin
        cap_we <= 1'b0;
        if (frame_done) begin
            cap_act <= 1'b1;
            cap_op <= last_mode == M_OP;
            cap_c <= '0;
            cap_rs <= rs_f;
            cap_rf <= run_frames;
        end
        if (cap_act) begin
            cap_c <= cap_c + 3'd1;
            if (cap_c != 3'd0 && cap_c <= 3'd4) cv[cap_c[1:0] - 2'd1] <= vq_s;
            if (cap_c == 3'd2) begin             // cv[0] is in
                f_edge <= prev_ok && prev_a < 0 && cv[0] >= 0;
                f_to   <= cap_timeout != 0 && cap_waited >= cap_timeout;
                f_ph0  <= cap_phase == 0;
                f_phw  <= cap_phase + 1 == cap_decim;
                f_dec1 <= cap_decim == 1;
                f_lastc <= cap_count + 1 == cap_len;
                f_len1 <= cap_len == 1;
                ph_inc <= cap_phase + 1;
                wt_inc <= cap_waited + 1;
                n_inc  <= cap_count + 1;
            end
            if (cap_c == 3'd5 && cap_op) begin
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
                        cap_wa <= cap_count[9:0];
                        cap_count <= n_inc;
                        if (f_lastc) cap_state <= C_DONE;
                    end
                    cap_phase <= f_phw ? '0 : ph_inc;
                end
                prev_a <= cv[0];
                prev_ok <= 1'b1;
            end
            if (cap_c == 3'd5) begin
                for (int c = 0; c < 4; c++) cap_wd[c] <= cv[c];
                cap_act <= 1'b0;
            end
        end
        chan_v_o  <= cap_act && cap_c == 3'd5 && !rst;
        chan_op_o <= cap_op;
        // settings and arming (applied writes come only while the capture rests)
        if (q_ctl && qa[3:0] == 4'hA) cap_slots <= qd[31:0];
        if (q_ctl && qa[3:0] == 4'hB) cap_decim <= qd[31:0];
        if (q_ctl && qa[3:0] == 4'hC) cap_len <= qd[12:0];
        if (q_ctl && qa[3:0] == 4'hE) cap_timeout <= qd[31:0];
        if (q_ctl && qa[3:0] == 4'hD) begin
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

    // ---- host reads ------------------------------------------------------------------------------------
    logic        r1_v, r1_pv, r1_z;
    logic [15:0] r1_a;
    logic [31:0] r1_ovl;
    logic [31:0] cq [0:3];
    logic signed [47:0] uq_s;
    assign uq_s = uq;
    always_ff @(posedge clk) begin
        if (rd_en && rd_port && !host_ok) begin
            rq_v <= 1'b1;  rq_a <= rd_addr;
        end else if (rq_v && host_ok)
            rq_v <= 1'b0;
        cq[0] <= cap_mem0[h_addr[9:0]];
        cq[1] <= cap_mem1[h_addr[9:0]];
        cq[2] <= cap_mem2[h_addr[9:0]];
        cq[3] <= cap_mem3[h_addr[9:0]];
        r1_v <= h_go;
        r1_a <= h_addr;
        r1_pv <= pvalid[h_addr[6:0]];
        case (h_addr[1:0])
            2'd0:    r1_ovl <= overload[31:0];
            2'd1:    r1_ovl <= overload[63:32];
            2'd2:    r1_ovl <= overload[95:64];
            default: r1_ovl <= overload[127:96];
        endcase
        r1_z <= h_addr[5] ? zph[h_addr[0]] : zst[h_addr[2:0]];
        rd_valid <= r1_v;
        casez (r1_a)
            16'b0000_0000_0???_????: rd_data <= {{32{vq[31]}}, vq};
            16'b0000_0001_0???_????: rd_data <= r1_pv ? {32'd0, pq} : 64'd0;
            16'b0000_0010_0000_00??: rd_data <= {32'd0, r1_ovl};
            16'h0300: rd_data <= {59'd0, idle, bank, any_ovl, last_mode};
            16'h0301: rd_data <= {32'd0, frames};
            16'h0302: rd_data <= {32'd0, run_frames};
            16'h0303: rd_data <= {32'd0, last_clocks};
            16'h0304: rd_data <= {32'd0, max_clocks};
            16'h0305: rd_data <= {32'd0, late};
            16'h0306: rd_data <= {45'd0, cap_to, cap_state, 3'b000, cap_count};
            16'h0307: rd_data <= {32'd0, cap_trig};
            16'b1000_00??_????_????, 16'b1001_00??_????_????, 16'b1010_00??_????_????, 16'b1011_00??_????_????:
                      rd_data <= {{32{cq[r1_a[13:12]][31]}}, cq[r1_a[13:12]]};
            16'b0000_0011_0001_0???: rd_data <= r1_z ? 64'd0 : {{16{uq_s[47]}}, uq_s};
            16'b0000_0011_0010_000?: rd_data <= r1_z ? 64'd0 : {16'd0, uq};
            default:  rd_data <= '0;
        endcase
        if (rst) begin r1_v <= 1'b0; rd_valid <= 1'b0; rq_v <= 1'b0; end
    end

endmodule

// A signed 46 x 34-bit product, five clocks after the operands (six multipliers of 18 x 18 bits):
// a = a2 2^34 + a1 2^17 + a0, b = b1 2^17 + b0 with a0, a1, b0 unsigned.
module ac_mul46x34 (
    input  logic               clk,
    input  logic signed [45:0] a,
    input  logic signed [33:0] b,
    output logic signed [79:0] p
);
    logic signed [45:0] ar;
    logic signed [33:0] br;
    logic signed [17:0] a0, a1, b0;
    logic signed [11:0] a2;
    logic signed [16:0] b1;
    assign a0 = $signed({1'b0, ar[16:0]});
    assign a1 = $signed({1'b0, ar[33:17]});
    assign a2 = $signed(ar[45:34]);
    assign b0 = $signed({1'b0, br[16:0]});
    assign b1 = $signed(br[33:17]);

    logic signed [35:0] pp00, pp10;
    logic signed [34:0] pp01, pp11;
    logic signed [29:0] pp20;
    logic signed [28:0] pp21;
    logic signed [36:0] m1, m2;
    logic signed [35:0] pp00_d;
    logic signed [28:0] pp21_d;
    logic signed [55:0] lo;
    logic signed [46:0] hi;

    always_ff @(posedge clk) begin
        ar <= a;
        br <= b;
        pp00 <= a0 * b0;
        pp01 <= a0 * b1;
        pp10 <= a1 * b0;
        pp11 <= a1 * b1;
        pp20 <= a2 * b0;
        pp21 <= a2 * b1;
        m1 <= pp01 + pp10;
        m2 <= pp11 + pp20;
        pp00_d <= pp00;
        pp21_d <= pp21;
        lo <= pp00_d + (m1 <<< 17);
        hi <= m2 + (pp21_d <<< 17);
        p  <= lo + (hi <<< 34);
    end
endmodule
