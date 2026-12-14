// FANACOM - test T1 of design/max1000-accelerometer.md: the accelerometer unit max1000_accel against
// the LIS3DH model (lis3dh_model.sv) at its pins: the start (WHO_AM_I, CTRL_REG4, CTRL_REG1), every
// reading the model makes is published once, in order, with X, Y and Z right (the model updates the
// axes one after the other and sets ZYXDA when all three are new, as the chip does), no reading comes
// while the unit reads the outputs (it reads them right after ZYXDA); a new full scale reaches
// CTRL_REG4, the SPI timing the chip needs (CS setup and hold, SPC period, SPC high while idle),
// and a missing chip (SDO pulled high: not present, nothing read, tried again).
// Run: fpga\sim\run_accel_sim.ps1 [-Tv <ns>] (prints PASS or the failures).
`timescale 1ns / 1ps

module tb_accel;
`ifndef TV
    localparam real TV = 50.0;
`else
    localparam real TV = `TV;
`endif
    logic clk = 0, rst = 1;
    always #5 clk = ~clk;                    // 100 MHz

    integer errors = 0;
    task automatic fail(input string what);
        begin errors = errors + 1;  $display("FAIL %0t: %s", $time, what); end
    endtask

    // ---- the unit and the chip ----------------------------------------------------------------------
    logic        cfg_we = 0;
    logic [1:0]  cfg_fs = 0;
    logic        cs, spc, sdi, new_v, present, running;
    wire         sdo;
    logic [15:0] x, y, z, count;
    logic [7:0]  who;
    logic [1:0]  fs;
    max1000_accel #(.START_CLOCKS(2000), .POLL_CLOCKS(400)) dut (
        .clk(clk), .rst(rst), .cfg_we(cfg_we), .cfg_fs(cfg_fs), .cs(cs), .spc(spc), .sdi(sdi), .sdo(sdo),
        .new_v(new_v), .x(x), .y(y), .z(z), .count(count), .who(who), .present(present), .running(running), .fs(fs));
    lis3dh_model #(.TV(TV), .PERIOD(100000.0)) chip (.cs(cs), .spc(spc), .sdi(sdi), .sdo(sdo));

    // a second unit with no chip on its pins
    logic        cs2, spc2, sdi2, new2, present2, running2;
    wire         sdo2;
    logic [7:0]  who2;
    logic [15:0] x2, y2, z2, count2;
    logic [1:0]  fs2;
    max1000_accel #(.START_CLOCKS(2000), .POLL_CLOCKS(400)) dut2 (
        .clk(clk), .rst(rst), .cfg_we(1'b0), .cfg_fs(2'd0), .cs(cs2), .spc(spc2), .sdi(sdi2), .sdo(sdo2),
        .new_v(new2), .x(x2), .y(y2), .z(z2), .count(count2), .who(who2), .present(present2), .running(running2), .fs(fs2));
    lis3dh_model #(.TV(TV), .PRESENT(1'b0)) none (.cs(cs2), .spc(spc2), .sdi(sdi2), .sdo(sdo2));

    // ---- every reading: in order, once, the model's values -------------------------------------------
    integer got = 0, last = 0, tries2 = 0;
    always @(posedge clk) if (new_v) begin
        got = got + 1;
        if (chip.n_read <= last) fail($sformatf("reading %0d came twice", chip.n_read));
        if (x !== chip.sample(chip.n_read, 0) || y !== chip.sample(chip.n_read, 1) || z !== chip.sample(chip.n_read, 2))
            fail($sformatf("reading %0d: %h %h %h, the chip had %h %h %h", chip.n_read, x, y, z,
                 chip.sample(chip.n_read, 0), chip.sample(chip.n_read, 1), chip.sample(chip.n_read, 2)));
        if (count != got) fail($sformatf("count %0d after %0d readings", count, got));
        last = chip.n_read;
    end
    always @(negedge cs2) tries2 = tries2 + 1;
`ifdef DEBUG_READS
    always @(posedge cs) if (dut.q == dut.Q_READ) $display("%0t read: status %h made %0d read %0d", $time, dut.rx[55:48], chip.n_made, chip.n_read);
`endif
    always @(posedge clk) if (new2) fail("a reading without a chip");

    initial begin
        repeat (10) @(posedge clk);
        rst = 0;
        #(100_000);                                          // start and some readings
        if (who !== 8'h33 || !present || !running) fail($sformatf("start: who %h present %b running %b", who, present, running));
        if (chip.regs[8'h23] !== 8'h88) fail($sformatf("CTRL_REG4 %h, not 88", chip.regs[8'h23]));
        if (chip.regs[8'h20] !== 8'h97) fail($sformatf("CTRL_REG1 %h, not 97", chip.regs[8'h20]));
        #(2_900_000);                                        // 3 ms: about 30 readings
        if (got > chip.n_read || chip.n_read - got > 1)          // one may be on its way out of the unit
            fail($sformatf("%0d readings published of %0d read", got, chip.n_read));
        if (chip.n_late != 0) fail($sformatf("%0d readings came during a data read", chip.n_late));
        if (chip.n_made - chip.n_read > 1) fail($sformatf("made %0d, read %0d: readings lost", chip.n_made, chip.n_read));
        // a new full scale
        @(posedge clk) begin cfg_we <= 1;  cfg_fs <= 2'd2; end
        @(posedge clk) cfg_we <= 0;
        #(100_000);
        if (chip.regs[8'h23] !== 8'hA8 || fs !== 2'd2) fail($sformatf("full scale: CTRL_REG4 %h fs %0d", chip.regs[8'h23], fs));
        #(1_000_000);
        if (chip.n_made - chip.n_read > 1) fail($sformatf("after the new scale: made %0d, read %0d", chip.n_made, chip.n_read));
        // no chip: WHO_AM_I reads FF, tried again after the start wait
        if (who2 !== 8'hFF || present2 || running2) fail($sformatf("no chip: who %h present %b running %b", who2, present2, running2));
        if (tries2 < 20) fail($sformatf("no chip: tried %0d times", tries2));
        if (chip.bad_timing != 0) fail($sformatf("SPI timing broken %0d times", chip.bad_timing));
        if (errors == 0) $display("PASS (TV %0.1f ns): %0d readings published, %0d came during a transfer, the last %0d of %0d made",
                                  TV, got, chip.n_late, chip.n_read, chip.n_made);
        else $display("FAILED: %0d", errors);
        $finish;
    end
endmodule
