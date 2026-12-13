// Unit testbench of the engine (design 7): replays the vector files of tools/RtlVectors and compares
// every frame with the C# model, bit for bit: values, mode, run frames, overload lamps, peaks,
// integrator states and generator phases. The file list is vectors/vectors.lst (run directory).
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

    ac_engine dut (.*);

    int errors, total_errors, frames_checked, max_clocks, sum_clocks;
    int slots;
    logic [63:0] buffer [0:255];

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
            errors = 0;  frames_checked = 0;  max_clocks = 0;  sum_clocks = 0;  title = file;

            while ($fscanf(fd, "%s", cmd) == 1) begin
                if (cmd == "#") begin
                    void'($fgets(line, fd));
                    title = line.substr(1, line.len() - 2);
                end else if (cmd == "N") begin
                    code = $fscanf(fd, "%d", slots);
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
                end else if (cmd == "END") begin
                    break;
                end
            end
            $fclose(fd);
            $display("%s %-45s frames %5d  clocks per frame max %4d mean %6.1f  mismatches %0d",
                     errors == 0 ? "PASS" : "FAIL", title, frames_checked, max_clocks,
                     frames_checked == 0 ? 0.0 : real'(sum_clocks) / frames_checked, errors);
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

        $display("%s: %0d files, %0d mismatches", total_errors == 0 ? "ALL PASS" : "FAILED", n_files, total_errors);
        $finish;
    end
endmodule
