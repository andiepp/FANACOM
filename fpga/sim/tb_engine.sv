// Unit testbench of the engine (design 7): replays the vector files of tools/RtlVectors and compares
// every frame with the C# model, bit for bit: values, mode, run frames, overload lamps, peaks,
// integrator states and generator phases. The file list is vectors/vectors.lst (run directory).
// With +define+AXI the same checks go through the AXI4-Lite wrapper fanacom_top (design 4.9).
// With +define+SERIAL they run on the entry board's serial engine ac_serial (design 4.12), which also
// has every frame's clocks checked (K in the vector file).
`timescale 1ns / 1ps

module tb_engine;
    logic clk = 1'b0, rst = 1'b1;
    always #2.5 clk = ~clk;                   // 200 MHz

    logic        wr_valid = 1'b0, wr_ready;
    logic [15:0] wr_addr = '0;
    logic [63:0] wr_data = '0;
    logic        rd_en = 1'b0, rd_valid;
    logic [15:0] rd_addr = '0;
    logic [63:0] rd_data;
    logic        idle, frame_done;

    int errors, total_errors, frames_checked, max_clocks, sum_clocks, captures, k_clocks;
    logic [1:0]  mode_o;
    logic        ovl_o;
    int slots;
    logic [63:0] buffer [0:4095];

`ifdef AXI
    logic [19:0] awaddr = '0, araddr = '0;
    logic [31:0] wdata = '0, rdata;
    logic        awvalid = 1'b0, wvalid = 1'b0, arvalid = 1'b0, awready, wready, bvalid, arready, rvalid;
    logic [3:0]  led, dac, cmp;
    logic [1:0]  sw = 2'b00;
    logic [3:0]  btn = 4'b0000;
    logic [5:0]  rgb;
    logic [1:0]  bresp, rresp;

    fanacom_top #(.DEBOUNCE(40), .REFRESH_BITS(12)) dut (
        .s_axi_aclk(clk), .s_axi_aresetn(!rst),
        .s_axi_awaddr(awaddr), .s_axi_awprot(3'd0), .s_axi_awvalid(awvalid), .s_axi_awready(awready),
        .s_axi_wdata(wdata), .s_axi_wstrb(4'hF), .s_axi_wvalid(wvalid), .s_axi_wready(wready),
        .s_axi_bresp(bresp), .s_axi_bvalid(bvalid), .s_axi_bready(1'b1),
        .s_axi_araddr(araddr), .s_axi_arprot(3'd0), .s_axi_arvalid(arvalid), .s_axi_arready(arready),
        .s_axi_rdata(rdata), .s_axi_rresp(rresp), .s_axi_rvalid(rvalid), .s_axi_rready(1'b1),
        .led(led), .an_p(9'd0), .an_n(9'd0), .dac(dac), .cmp(cmp), .sw(sw), .btn(btn), .rgb(rgb));

    // AXI4-Lite transfers as the PS makes them; every task starts and ends 1 ns after a clock edge
    task automatic axi_write(input logic [19:0] a, input logic [31:0] d);
        bit aw_done = 0, b_done = 0, hs_aw, hs_b;
        int guard = 0;
        awaddr = a;  wdata = d;  awvalid = 1'b1;  wvalid = 1'b1;
        while (!(aw_done && b_done)) begin
            if (++guard == 2000) begin $display("AXI write %h hangs: aw_done %0d b_done %0d", a, aw_done, b_done); $finish; end
            hs_aw = awvalid && awready && wready;
            hs_b  = bvalid;
            @(posedge clk); #1;
            if (hs_aw) begin awvalid = 1'b0;  wvalid = 1'b0;  aw_done = 1; end
            if (hs_b) b_done = 1;
        end
    endtask

    task automatic axi_read(input logic [19:0] a, output logic [31:0] d);
        bit ar_done = 0, r_done = 0, hs_ar, hs_r;
        int guard = 0;
        araddr = a;  arvalid = 1'b1;
        while (!(ar_done && r_done)) begin
            if (++guard == 2000) begin $display("AXI read %h hangs: ar_done %0d r_done %0d", a, ar_done, r_done); $finish; end
            hs_ar = arvalid && arready;
            hs_r  = rvalid;
            if (hs_r) d = rdata;
            @(posedge clk); #1;
            if (hs_ar) begin arvalid = 1'b0;  ar_done = 1; end
            if (hs_r) r_done = 1;
        end
    endtask

    task automatic push(input logic [15:0] a, input logic [63:0] d);
        axi_write({1'b0, a, 3'b000}, d[31:0]);
        axi_write({1'b0, a, 3'b100}, d[63:32]);
    endtask

    task automatic read_one(input logic [15:0] a, output logic [63:0] d);
        axi_read({1'b0, a, 3'b000}, d[31:0]);
        axi_read({1'b0, a, 3'b100}, d[63:32]);
    endtask

    task automatic read_block(input logic [15:0] base, input int n);   // low words only
        for (int k = 0; k < n; k++) begin
            buffer[k][63:32] = '0;
            axi_read({1'b0, base + 16'(k), 3'b000}, buffer[k][31:0]);
        end
    endtask

    task automatic wait_idle();
        logic [63:0] s;
        int guard = 0;
        do begin
            read_one(16'h0300, s);
            if (++guard == 2000) begin $display("wait_idle hangs: status %h", s); $finish; end
        end while (!s[4]);
    endtask
`else
    logic [127:0] chan_o;
    logic        chan_v_o, chan_op_o;
    logic        cmp_v_o, cmp_dec_o;
    logic [7:0]  cmp_slot_o;
    logic        slot_we_o;
    logic [7:0]  slot_addr_o;
    logic [31:0] slot_val_o;
`ifdef SERIAL
    ac_serial dut (.*);
`else
    ac_engine dut (.*);
`endif

    task automatic push(input logic [15:0] a, input logic [63:0] d);
        wr_addr = a;  wr_data = d;  wr_valid = 1'b1;
        do @(posedge clk); while (!wr_ready);
        #1 wr_valid = 1'b0;
    endtask

    // n consecutive reads from base into buffer, one a clock
    task automatic read_block(input logic [15:0] base, input int n);
        for (int k = 0; k < n + 2; k++) begin
            rd_en = k < n;
            rd_addr = base + 16'(k);
            @(posedge clk);
            #1;
            if (k >= 1 && rd_valid) buffer[k - 1] = rd_data;
        end
        rd_en = 1'b0;
        @(posedge clk); #1;
        buffer[n - 1] = rd_valid ? rd_data : buffer[n - 1];
    endtask

    function automatic logic [63:0] read_one_result();
        return buffer[0];
    endfunction

    task automatic read_one(input logic [15:0] a, output logic [63:0] d);
        rd_en = 1'b1;  rd_addr = a;
        @(posedge clk); #1 rd_en = 1'b0;
        @(posedge clk); #1;
        d = rd_data;
    endtask

    task automatic wait_idle();
        do begin @(posedge clk); #1; end while (!idle);
    endtask
`endif

    task automatic fail(input string what);
        errors++;
        if (errors <= 20) $display("  MISMATCH %s", what);
    endtask

    initial begin
        int lst, fd, code, n_files;
        string file, cmd, line, title;
        logic [63:0] d, expect64;
        int mode, frames, run_frames, any_ovl, unit;
        logic [31:0] expect32;

        lst = $fopen("vectors/vectors.lst", "r");
        if (lst == 0) begin $display("no vectors/vectors.lst"); $finish; end
        total_errors = 0;
        n_files = 0;
        while ($fgets(file, lst) > 0) begin
            if (file.len() < 2) continue;
            if (file[file.len() - 1] == "\n") file = file.substr(0, file.len() - 2);
            if (file[file.len() - 1] == "\r") file = file.substr(0, file.len() - 2);
            fd = $fopen(file, "r");
            if (fd == 0) begin $display("cannot open %s", file); total_errors++; continue; end
            n_files++;

            // a fresh machine for every file
            rst = 1'b1;
            repeat (4) @(posedge clk);
            #1 rst = 1'b0;
            errors = 0;  frames_checked = 0;  max_clocks = 0;  sum_clocks = 0;  captures = 0;  title = file;  k_clocks = -1;

            while ($fscanf(fd, "%s", cmd) == 1) begin
                if (cmd == "#") begin
                    void'($fgets(line, fd));
                    title = line.substr(1, line.len() - 2);
                end else if (cmd == "N") begin
                    code = $fscanf(fd, "%d", slots);
                end else if (cmd == "K") begin
                    code = $fscanf(fd, "%d", k_clocks);
                end else if (cmd == "W") begin
                    logic [15:0] a;
                    code = $fscanf(fd, "%h %h", a, d);
                    push(a, d);
                end else if (cmd == "F") begin
                    code = $fscanf(fd, "%d %d %d %d", mode, frames, run_frames, any_ovl);
                    push(16'h0105, 64'd1);                       // one frame
                    wait_idle();
                    frames_checked++;
                    read_one(16'h0300, d);
                    if (d[1:0] != 2'(mode)) fail($sformatf("frame %0d: mode %0d, model %0d", frames, d[1:0], mode));
                    if (d[2] != any_ovl[0]) fail($sformatf("frame %0d: any overload %0d, model %0d", frames, d[2], any_ovl));
                    read_one(16'h0301, d);
                    if (d[31:0] != 32'(frames)) fail($sformatf("frame count %0d, model %0d", d[31:0], frames));
                    read_one(16'h0302, d);
                    if (d[31:0] != 32'(run_frames)) fail($sformatf("frame %0d: run frames %0d, model %0d", frames, d[31:0], run_frames));
                    read_one(16'h0303, d);
                    if (int'(d[31:0]) > max_clocks) max_clocks = d[31:0];
                    if (k_clocks >= 0 && int'(d[31:0]) != k_clocks) fail($sformatf("frame %0d: %0d clocks, SerialImage %0d", frames, d[31:0], k_clocks));
                    sum_clocks += d[31:0];
                    read_block(16'h0000, slots);
                    for (int s = 0; s < slots; s++) begin
                        code = $fscanf(fd, "%h", expect32);
                        if (buffer[s][31:0] !== expect32)
                            fail($sformatf("frame %0d slot %0d: %h, model %h", frames, s, buffer[s][31:0], expect32));
                    end
                end else if (cmd == "P") begin
                    read_block(16'h0100, slots);
                    for (int s = 0; s < slots; s++) begin
                        code = $fscanf(fd, "%h", expect32);
                        if (buffer[s][31:0] !== expect32)
                            fail($sformatf("after frame %0d: peak of slot %0d %h, model %h", frames, s, buffer[s][31:0], expect32));
                    end
                end else if (cmd == "O") begin
                    read_block(16'h0200, 8);
                    for (int k = 0; k < 8; k++) begin
                        code = $fscanf(fd, "%h", expect32);
                        if (buffer[k][31:0] !== expect32)
                            fail($sformatf("after frame %0d: overload word %0d %h, model %h", frames, k, buffer[k][31:0], expect32));
                    end
                end else if (cmd == "S" || cmd == "G") begin
                    code = $fscanf(fd, "%d %h", unit, expect64);
                    read_one(cmd == "S" ? 16'h0310 + 16'(unit) : 16'h0320 + 16'(unit), d);
                    if (d !== expect64)
                        fail($sformatf("after frame %0d: %s%0d state %h, model %h", frames, cmd == "S" ? "I" : "G", unit, d, expect64));
                end else if (cmd == "C") begin
                    int cstate, ccount, ctrig, cto;
                    code = $fscanf(fd, "%d %d %d %d", cstate, ccount, ctrig, cto);
                    read_one(16'h0306, d);
                    if (d[17:16] != 2'(cstate) || d[12:0] != 13'(ccount) || (ccount > 0 && d[18] != cto[0]))
                        fail($sformatf("after frame %0d: capture state %0d count %0d timeout %0d, model %0d %0d %0d", frames, d[17:16], d[12:0], d[18], cstate, ccount, cto));
                    read_one(16'h0307, d);
                    if (ccount > 0 && d[31:0] != 32'(ctrig))
                        fail($sformatf("after frame %0d: capture trigger at run frame %0d, model %0d", frames, d[31:0], ctrig));
                    for (int c = 0; c < 4; c++) begin
                        if (ccount > 0) read_block(16'h8000 + 16'(c * 16'h1000), ccount);
                        for (int i = 0; i < ccount; i++) begin
                            code = $fscanf(fd, "%h", expect32);
                            if (buffer[i][31:0] !== expect32)
                                fail($sformatf("after frame %0d: capture channel %0d sample %0d %h, model %h", frames, c, i, buffer[i][31:0], expect32));
                        end
                    end
                    captures++;
                end else if (cmd == "END") begin
                    break;
                end
            end
            $fclose(fd);
            $display("%s %-45s frames %5d  clocks per frame max %4d mean %6.1f  captures %0d  mismatches %0d",
                     errors == 0 ? "PASS" : "FAIL", title, frames_checked, max_clocks,
                     frames_checked == 0 ? 0.0 : real'(sum_clocks) / frames_checked, captures, errors);
            total_errors += errors;
        end
        $fclose(lst);

        // the frame clock, on the machine the last file left: the longest frame so far, then timed frames
        begin
            logic [63:0] f0, f1, l0, l1;
            errors = 0;
            read_one(16'h0304, d);
            if (int'(d[31:0]) != max_clocks) fail($sformatf("longest frame %0d, the frames read %0d", d[31:0], max_clocks));
            read_one(16'h0301, f0);  read_one(16'h0305, l0);
            push(16'h0104, 64'(max_clocks + 40));                  // a period the frames fit into
            repeat (20 * (max_clocks + 40) + 10) @(posedge clk);
            #1 read_one(16'h0301, f1);  read_one(16'h0305, l1);
            if (f1 - f0 < 19 || f1 - f0 > 21 || l1 != l0)
                fail($sformatf("period %0d: %0d frames in 20 periods, %0d late", max_clocks + 40, f1 - f0, l1 - l0));
            push(16'h0104, 64'(max_clocks / 2));                    // too short: every period late
            repeat (20 * (max_clocks / 2)) @(posedge clk);
            #1 read_one(16'h0301, f0);  read_one(16'h0305, l0);
            if (f0 - f1 < 8 || f0 - f1 > 12 || l0 - l1 < 8)
                fail($sformatf("period %0d: %0d frames in 20 periods, %0d late", max_clocks / 2, f0 - f1, l0 - l1));
            push(16'h0104, 64'd0);                                  // back to step mode
            wait_idle();
            $display("%s %-45s mismatches %0d", errors == 0 ? "PASS" : "FAIL", "Frame clock (timed frames, late count)", errors);
            total_errors += errors;
        end

`ifdef AXI
        // the outside world (4.10), on the machine the last file left, in step mode. The XADC stand-in
        // gives input n the result 0x1000 (n + 1) + 0x0123.
        begin
            logic [63:0] v, r;
            int sa, sb, ones, cs, cd, seen;
            errors = 0;
            sa = slots;  sb = slots + 1;                           // slots no element writes
            push(16'hF002, {32'd0, 16'h8000, 7'd0, 1'b1, 8'(sa)}); // A2 -> sa, zero code mid-range
            push(16'hF000, {32'd0, 16'hFFFF, 7'd0, 1'b1, 8'(sb)}); // A0 -> sb, zero code 0xFFFF: clamped
            repeat (2000) @(posedge clk);
            #1 wait_idle();
            read_one(16'(sa), v);
            if (v[31:0] != 32'((12579 - 32768) <<< 15)) fail($sformatf("A2 into slot %0d: %h", sa, v[31:0]));
            read_one(16'(sb), v);
            if (v[31:0] != 32'(-40960 <<< 15)) fail($sformatf("A0 clamped into slot %0d: %h", sb, v[31:0]));
            read_one(16'hF002, r);
            if (r[15:0] != 16'h3123 || r[31:16] == 0 || r[63:32] != 0) fail($sformatf("input register A2: %h", r));
            read_one(16'hF009, r);
            if (r != 0) fail($sformatf("no input 9: %h", r));

            // DAC: channels A and B on the two slots, one frame, the codes as 0.8 x value
            push(16'h010A, {32'd0, 16'd0, 8'(sb), 8'(sa)});
            push(16'h0105, 64'd1);
            wait_idle();
            repeat (10) @(posedge clk);
            #1;
            for (int c = 0; c < 2; c++) begin
                longint x, s, q, code;
                read_one(16'(c == 0 ? sa : sb), v);
                x = longint'(signed'(v[31:0]));
                s = (x - (x >>> 2)) + ((x >>> 4) - (x >>> 6)) + (x >>> 8);
                q = s >>> 15;
                code = q > 32767 ? 65535 : q < -32767 ? 1 : q + 32768;
                read_one(16'hF020 + 16'(c), r);
                if (r[31:0] != 32'(code)) fail($sformatf("DAC %0d: code %0d, expected %0d", c, r[31:0], code));
                if (c == 0) cs = int'(code);
            end
            // its sigma-delta: ones in 65536 updates at 25 MHz = the code
            ones = 0;
            repeat (65536) begin
                repeat (8) @(posedge clk);
                ones += dac[0];
            end
            #1;
            if (ones < cs - 1 || ones > cs + 1) fail($sformatf("DAC A: %0d ones in 65536, code %0d", ones, cs));

            // comparator pin: the first comparator a frame decides, then its pin after the next frame
            seen = 0;
            fork
                begin
                    push(16'h0105, 64'd1);
                    wait_idle();
                end
                forever begin
                    @(posedge clk);
                    if (dut.engine.cmp_v_o && !seen) begin seen = 1;  cs = dut.engine.cmp_slot_o; end
                end
            join_any
            disable fork;
            if (seen) begin
                push(16'hF011, {32'd0, 23'd0, 1'b1, 8'(cs)});        // pin IO5 follows it
                cd = -1;
                fork
                    begin
                        push(16'h0105, 64'd1);
                        wait_idle();
                    end
                    forever begin
                        @(posedge clk);
                        if (dut.engine.cmp_v_o && dut.engine.cmp_slot_o == 8'(cs)) cd = dut.engine.cmp_dec_o;
                    end
                join_any
                disable fork;
                repeat (5) @(posedge clk);
                #1 read_one(16'hF011, r);
                if (cd < 0 || cmp[1] !== 1'(cd) || r[16] !== 1'(cd) || r[8:0] != {1'b1, 8'(cs)})
                    fail($sformatf("comparator pin on slot %0d: pin %b, register %h, decision %0d", cs, cmp[1], r, cd));
                if (cmp[0] !== 1'b0 || cmp[2] !== 1'b0) fail("pins that are off must stay low");
            end
            push(16'hF000, 64'd0);  push(16'hF002, 64'd0);  push(16'hF011, 64'd0);
            $display("%s %-45s mismatches %0d%s", errors == 0 ? "PASS" : "FAIL", "Outside world (inputs, DAC, comparator pin)", errors,
                     seen ? "" : " (no comparator in the last patch)");
            total_errors += errors;
        end

        // the board support package (6.11): SW1 and BTN2 into two free slots, LD4 r and LD5 g showing slots
        begin
            logic [63:0] v, r;
            int sa, sb, sc, on0, on4;
            errors = 0;
            sa = slots;  sb = slots + 1;  sc = slots + 2;
            push(16'hF041, {32'd0, 22'd0, 1'b1, 1'b1, 8'(sa)});   // SW1 -> sa, off value -1
            push(16'hF044, {32'd0, 22'd0, 1'b0, 1'b1, 8'(sb)});   // BTN2 -> sb, off value 0
            repeat (200) @(posedge clk);
            #1 wait_idle();
            read_one(16'(sa), v);
            if (v[31:0] != 32'hC0000000) fail($sformatf("SW1 off: slot %0d %h, expected -1", sa, v[31:0]));
            read_one(16'(sb), v);
            if (v[31:0] != 32'h00000000) fail($sformatf("BTN2 released: slot %0d %h, expected 0", sb, v[31:0]));
            // a bounce shorter than the debounce time changes nothing
            repeat (5) begin
                btn[2] = 1'b1;  repeat (10) @(posedge clk);
                btn[2] = 1'b0;  repeat (10) @(posedge clk);
            end
            repeat (200) @(posedge clk);
            #1 read_one(16'(sb), v);
            if (v[31:0] != 32'h00000000) fail($sformatf("BTN2 bounce: slot %0d %h", sb, v[31:0]));
            sw[1] = 1'b1;  btn[2] = 1'b1;
            repeat (300) @(posedge clk);
            #1 wait_idle();
            read_one(16'(sa), v);
            if (v[31:0] != 32'h40000000) fail($sformatf("SW1 on: slot %0d %h, expected +1", sa, v[31:0]));
            read_one(16'(sb), v);
            if (v[31:0] != 32'h40000000) fail($sformatf("BTN2 pressed: slot %0d %h, expected +1", sb, v[31:0]));
            read_one(16'hF041, r);
            if (r[31:0] != {15'd0, 1'b1, 6'd0, 1'b1, 1'b1, 8'(sa)}) fail($sformatf("SW1 register: %h", r[31:0]));
            btn[2] = 1'b0;
            repeat (300) @(posedge clk);
            #1 wait_idle();
            read_one(16'(sb), v);
            if (v[31:0] != 32'h00000000) fail($sformatf("BTN2 released again: slot %0d %h", sb, v[31:0]));

            // LEDs: LD4 r on SW1's slot (+1: full, rewritten every 4096 clocks), LD5 g on sc written with 0.5
            push(16'hF050, {32'd0, 23'd0, 1'b1, 8'(sa)});
            push(16'hF054, {32'd0, 23'd0, 1'b1, 8'(sc)});
            push(16'(sc), 64'h20000000);
            repeat (6000) @(posedge clk);
            #1 read_one(16'hF050, r);
            if (r[31:16] != 16'hFFFF || r[8:0] != {1'b1, 8'(sa)}) fail($sformatf("LD4 r register: %h", r[31:0]));
            read_one(16'hF054, r);
            if (r[31:16] != 16'h8000) fail($sformatf("LD5 g register: %h, expected code 8000", r[31:0]));
            on0 = 0;  on4 = 0;
            repeat (65536) begin
                repeat (8) @(posedge clk);
                on0 += rgb[0];  on4 += rgb[4];
                if (rgb[1] || rgb[2] || rgb[3] || rgb[5]) begin fail("an LED that is off shines"); break; end
            end
            #1;
            if (on0 < 16382 || on0 > 16384) fail($sformatf("LD4 r: %0d ones in 65536, expected 16383 (a quarter)", on0));
            if (on4 < 8191 || on4 > 8193) fail($sformatf("LD5 g: %0d ones in 65536, expected 8192", on4));
            push(16'(sc), 64'hE0000000);                           // -0.5: dark
            repeat (50) @(posedge clk);
            #1 read_one(16'hF054, r);
            if (r[31:16] != 16'd0) fail($sformatf("LD5 g below 0: code %h", r[31:16]));
            sw[1] = 1'b0;
            push(16'hF041, 64'd0);  push(16'hF044, 64'd0);  push(16'hF050, 64'd0);  push(16'hF054, 64'd0);
            repeat (100) @(posedge clk);
            #1;
            if (rgb != 6'd0) fail($sformatf("LEDs off: %b", rgb));
            $display("%s %-45s mismatches %0d", errors == 0 ? "PASS" : "FAIL", "Board support (switches, buttons, LEDs)", errors);
            total_errors += errors;
        end
        // the stream (4.11): channels on slots 0..3, OP, decimation 3, ten frames one by one; then the
        // FIFO holds the frames 1, 4, 7, 10, 16 bits of each channel (value >> 16)
        begin
            logic [63:0] v, r;
            logic [15:0] expect_s [0:3][0:3];
            int n;
            errors = 0;
            push(16'h010A, 64'h03020100);
            push(16'h0100, 64'd1);                                  // OP
            push(16'hF030, 64'd3);
            n = 0;
            for (int f = 0; f < 10; f++) begin
                push(16'h0105, 64'd1);
                wait_idle();
                repeat (10) @(posedge clk);
                #1;
                if (f % 3 == 0) begin
                    for (int c = 0; c < 4; c++) begin
                        read_one(16'(c), v);
                        expect_s[n][c] = v[31:16];
                    end
                    n++;
                end
            end
            read_one(16'hF030, r);
            if (r[12:0] != 13'(n) || r[31:16] != 0) fail($sformatf("stream status %h, expected %0d samples, none lost", r[31:0], n));
            for (int k = 0; k < n; k++) begin
                read_one(16'hF031, r);
                if (r != {expect_s[k][3], expect_s[k][2], expect_s[k][1], expect_s[k][0]})
                    fail($sformatf("stream sample %0d: %h, expected %h %h %h %h", k, r, expect_s[k][3], expect_s[k][2], expect_s[k][1], expect_s[k][0]));
            end
            read_one(16'hF030, r);
            if (r[12:0] != 0) fail($sformatf("stream not empty after %0d reads: %h", n, r[31:0]));
            push(16'hF030, 64'd0);                                  // off: no samples
            push(16'h0105, 64'd2);
            wait_idle();
            repeat (10) @(posedge clk);
            #1 read_one(16'hF030, r);
            if (r[31:0] != 0) fail($sformatf("stream off still takes samples: %h", r[31:0]));
            push(16'h0100, 64'd0);                                  // IC
            $display("%s %-45s mismatches %0d", errors == 0 ? "PASS" : "FAIL", "Stream (FIFO of OP frames, decimation)", errors);
            total_errors += errors;
        end
`endif
        $display("%s: %0d files, %0d mismatches", total_errors == 0 ? "ALL PASS" : "FAILED", n_files, total_errors);
        $finish;
    end
endmodule
