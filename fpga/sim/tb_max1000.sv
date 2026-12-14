// The MAX1000 top level's serial protocol (fpga/max1000/fanacom_max1000.sv) at 4 Mbaud, against the
// Arty firmware's rules (design 5): every command, the error answers, the restart after a pause, the
// engine reset, and the outside world's registers (inputs from the ADC model, LEDs, the button, the
// accelerometer with the LIS3DH model: test T2 of design/max1000-accelerometer.md).
//   run_max1000_sim.ps1
`timescale 1ns / 1ps

module tb_max1000;
    localparam int BITNS = 250;                  // 4 Mbaud
    logic clk12 = 1'b0, btn = 1'b1, rxd = 1'b1;
    logic txd;
    logic [7:0] led;
    logic [3:0] dac;
    logic [1:0] cmp;
    always #41.667 clk12 = !clk12;

    logic sen_cs, sen_spc, sen_sdi;
    wire  sen_sdo;
    fanacom_max1000 #(.REFRESH_BITS(12), .DEBOUNCE_TICKS(2), .TIMEOUT_TICKS(4), .ACCEL_START(2000)) dut (
        .CLK12M(clk12), .USER_BTN(btn), .UART_RXD(rxd), .UART_TXD(txd), .LED(led), .DAC(dac), .CMP(cmp),
        .SEN_CS(sen_cs), .SEN_SPC(sen_spc), .SEN_SDI(sen_sdi), .SEN_SDO(sen_sdo));
    lis3dh_model #(.TV(50.0), .PERIOD(100000.0)) chip (.cs(sen_cs), .spc(sen_spc), .sdi(sen_sdi), .sdo(sen_sdo));

    int errors = 0;
    // a value of the chip's last or the reading before (a read over the serial port takes as long
    // as the model's 100 us between readings); slot: as the slot holds it (<< 15)
    function automatic bit recent(input longint v, input int axis, input bit slot);
        for (int n = chip.n_read - 1; n <= chip.n_read; n++) begin
            longint w = slot ? longint'(signed'(chip.sample(n, axis))) <<< 15 : longint'(chip.sample(n, axis));
            if (v == w) return 1'b1;
        end
        return 1'b0;
    endfunction
    task automatic check(input bit ok, input string what);
        if (!ok) begin
            errors++;
            $display("FAIL %s", what);
        end
    endtask

    function automatic logic [15:0] crc16(input byte unsigned d[$]);
        logic [15:0] c = 16'hFFFF;
        foreach (d[i]) begin
            c ^= {d[i], 8'h00};
            for (int k = 0; k < 8; k++) c = c[15] ? ({c[14:0], 1'b0} ^ 16'h1021) : {c[14:0], 1'b0};
        end
        return c;
    endfunction

    // ---- the PC's side of the serial port -------------------------------------------------------------
    task automatic send_byte(input byte unsigned b);
        rxd = 1'b0;  #(BITNS);
        for (int i = 0; i < 8; i++) begin rxd = b[i];  #(BITNS); end
        rxd = 1'b1;  #(BITNS);
    endtask

    byte unsigned rxq[$];
    initial forever begin
        byte unsigned b;
        @(negedge txd);
        #(BITNS * 3 / 2);
        for (int i = 0; i < 8; i++) begin b[i] = txd;  #(BITNS); end
        if (txd !== 1'b1) begin errors++;  $display("FAIL stop bit"); end
        rxq.push_back(b);
    end

    task automatic send_msg(input byte unsigned cmd, input byte unsigned p[$]);
        byte unsigned m[$];
        logic [15:0] c;
        m = {cmd, byte'(p.size() & 255), byte'(p.size() >> 8)};
        m = {m, p};
        c = crc16(m);
        send_byte(8'hA5);
        foreach (m[i]) send_byte(m[i]);
        send_byte(c[7:0]);
        send_byte(c[15:8]);
    endtask

    task automatic next_byte(output byte unsigned b);
        int t = 0;
        while (rxq.size() == 0) begin
            #100;
            if (++t > 200000) begin
                errors++;  $display("FAIL no answer");  $finish;
            end
        end
        b = rxq.pop_front();
    endtask

    // the answer to cmd: its status, and the payload after it
    task automatic answer(input byte unsigned cmd, output byte unsigned st, output byte unsigned p[$]);
        byte unsigned b, h[$];
        int len;
        do next_byte(b); while (b != 8'hA5);
        h = {};
        for (int i = 0; i < 3; i++) begin next_byte(b);  h.push_back(b); end
        len = h[1] | (h[2] << 8);
        for (int i = 0; i < len; i++) begin next_byte(b);  h.push_back(b); end
        begin
            byte unsigned c0, c1;
            next_byte(c0);  next_byte(c1);
            check({c1, c0} == crc16(h), $sformatf("answer CRC to %02X at %0t: %p crc %02X%02X", cmd, $time, h, c1, c0));
        end
        check(h[0] == (cmd | 8'h80), $sformatf("answer command %02X to %02X", h[0], cmd));
        check(len >= 1, "answer has a status");
        st = h[3];
        p = h[4:$];
    endtask

    task automatic transact(input byte unsigned cmd, input byte unsigned q[$], input byte unsigned want,
                            output byte unsigned p[$]);
        byte unsigned st;
        send_msg(cmd, q);
        answer(cmd, st, p);
        check(st == want, $sformatf("command %02X: status %0d, expected %0d", cmd, st, want));
    endtask

    function automatic void put16(ref byte unsigned q[$], input int v);
        q.push_back(byte'(v));  q.push_back(byte'(v >> 8));
    endfunction
    function automatic void put32(ref byte unsigned q[$], input longint v);
        for (int i = 0; i < 4; i++) q.push_back(byte'(v >> (8 * i)));
    endfunction
    function automatic void put64(ref byte unsigned q[$], input longint v);
        for (int i = 0; i < 8; i++) q.push_back(byte'(v >> (8 * i)));
    endfunction
    function automatic longint get(input byte unsigned p[$], input int at, input int n);
        longint v = 0;
        for (int i = n - 1; i >= 0; i--) v = (v << 8) | p[at + i];
        return v;
    endfunction

    task automatic write1(input int a, input longint d);
        byte unsigned q[$], p[$];
        put16(q, a);  put64(q, d);
        transact(8'h02, q, 0, p);
    endtask
    task automatic read1(input int a, output longint d);
        byte unsigned q[$], p[$];
        put16(q, a);
`ifdef DEBUG_READS
        $display("%0t read1 %04X", $time, a);
`endif
        transact(8'h03, q, 0, p);
        check(p.size() == 8, "read answers 8 bytes");
        d = get(p, 0, 8);
    endtask

    // ---- the test ---------------------------------------------------------------------------------
    initial begin
        byte unsigned q[$], p[$], st;
        longint d, d2;
        #20000;                                       // the PLL locks, the reset ends

        // hello
        transact(8'h01, {}, 0, p);
        check(p.size() == 21, $sformatf("hello length %0d", p.size()));
        check(get(p, 0, 4) == 32'h46414E41, "hello id");
        check(get(p, 4, 4) == 32'h00010000, "hello version");
        check(get(p, 8, 4) == 100000000, "hello clock");
        check(get(p, 12, 4) == 32'h00010001, "hello logic version");
        check(get(p, 16, 2) == 1024, "hello capture samples");
        check(get(p, 18, 2) == 2048, "hello largest payload");
        check(p[20] == 1, "hello profile");

        // write and read value slots (sign-extended)
        q = {};  put16(q, 5);  put64(q, 64'h12345678);  put16(q, 6);  put64(q, 64'hC0000000);
        transact(8'h02, q, 0, p);
        check(p.size() == 0, "write answers no data");
        q = {};  put16(q, 5);  put16(q, 6);
        transact(8'h03, q, 0, p);
        check(p.size() == 16, "read of two answers 16 bytes");
        check(get(p, 0, 8) == 64'h12345678, $sformatf("slot 5 = %016X", get(p, 0, 8)));
        check(get(p, 8, 8) == 64'hFFFFFFFFC0000000, $sformatf("slot 6 = %016X", get(p, 8, 8)));

        // write block, read block, read ranges
        q = {};  put16(q, 16);
        for (int i = 0; i < 6; i++) put32(q, 32'h01000000 * (i + 1) + i);
        transact(8'h06, q, 0, p);
        q = {};  put16(q, 16);  put16(q, 6);
        transact(8'h04, q, 0, p);
        check(p.size() == 24, "read block length");
        for (int i = 0; i < 6; i++)
            check(get(p, 4 * i, 4) == 32'h01000000 * (i + 1) + i, $sformatf("block word %0d", i));
        q = {};  put16(q, 18);  put16(q, 2);  put16(q, 5);  put16(q, 1);  put16(q, 16'hF040);  put16(q, 1);  put16(q, 30);  put16(q, 0);
        transact(8'h07, q, 0, p);
        check(p.size() == 16, $sformatf("read ranges length %0d", p.size()));
        check(get(p, 0, 4) == 32'h03000002 && get(p, 4, 4) == 32'h04000003 && get(p, 8, 4) == 32'h12345678 && get(p, 12, 4) == 0,
              "read ranges words");
        q = {};  put16(q, 0);  put16(q, 0);
        transact(8'h04, q, 0, p);
        check(p.size() == 0, "read block of none");

        // the engine runs frames
        write1(16'h0104, 200);
        read1(16'h0301, d);
        #20000;
        read1(16'h0301, d2);
        check(d2 > d + 10, $sformatf("frames %0d then %0d", d, d2));
        read1(16'h0303, d);
        check(d > 0 && d < 200, $sformatf("last clocks %0d", d));

        // the DAC codes follow channels A..D (all slot 0 now): 0 MU, then +1 MU as the Arty makes it
        write1(16'h0000, 0);
        #200;
        q = {};  put16(q, 16'hF020);  put16(q, 4);
        transact(8'h04, q, 0, p);
        for (int c = 0; c < 4; c++) check(get(p, 4 * c, 4) == 32'h8000, $sformatf("DAC %0d at 0 MU: %08X", c, get(p, 4 * c, 4)));
        write1(16'h0000, 64'h40000000);
        #200;
        read1(16'hF022, d);
        check(d == 32'hE680, $sformatf("DAC C at +1 MU: %08X", d));
        write1(16'h0000, 64'hFFFFFFFFC0000000);
        #200;
        read1(16'hF021, d);
        check(d == 65536 - 32'hE680 + 0, $sformatf("DAC B at -1 MU: %08X", d));
        write1(16'h0000, 0);

        // the errors
        send_byte(8'hA5);  send_byte(8'h01);  send_byte(0);  send_byte(0);  send_byte(8'h12);  send_byte(8'h34);
        answer(8'h01, st, p);
        check(st == 1, $sformatf("bad CRC: status %0d", st));
        transact(8'h08, {8'd0, 8'd0}, 2, p);
        transact(8'h0A, {8'd5}, 2, p);
        transact(8'h02, {8'd1, 8'd2, 8'd3}, 3, p);
        transact(8'h03, {8'd1}, 3, p);
        transact(8'h04, {8'd1, 8'd2}, 3, p);
        q = {};  put16(q, 0);  put16(q, 600);
        transact(8'h04, q, 3, p);                     // 2,400 bytes do not fit an answer
        q = {};  put16(q, 16'hFFFE);  put16(q, 4);
        transact(8'h04, q, 4, p);
        q = {};  put16(q, 16'hFFFF);  put32(q, 1);  put32(q, 2);
        transact(8'h06, q, 4, p);
        send_byte(8'hA5);  send_byte(8'h02);  send_byte(8'h00);  send_byte(8'h10);    // 4,096 bytes
        answer(8'h02, st, p);
        check(st == 3, $sformatf("too long: status %0d", st));

        // a pause inside a message starts over
        send_byte(8'hA5);  send_byte(8'h01);  send_byte(8'h00);
        #300000;
        transact(8'h01, {}, 0, p);
        check(p.size() == 21, "hello after a pause");

        // the outside world: inputs
        q = {};  put16(q, 16'hF003);  put64(q, 64'h80000120);        // input 3 -> slot 0x20, on
        put16(q, 16'hF005);  put64(q, 64'h90000121);                  // input 5 -> slot 0x21, zero 0x9000
        transact(8'h02, q, 0, p);
        #40000;
        read1(16'hF003, d);
        check(d[15:0] == 16'h92C0 && d[31:16] > 5, $sformatf("input 3 reads %08X", d));
        read1(16'h0020, d);
        check(d == longint'(16'h12C0) << 15, $sformatf("slot of input 3 = %016X", d));
        read1(16'h0021, d);
        check(d == longint'(16'h0F40) << 15, $sformatf("slot of input 5 = %016X", d));
        read1(16'hF005, d);
        check(d[15:0] == 16'h9F40, $sformatf("input 5 reads %08X", d));
        read1(16'hF003 - 3, d2);
        check(d2[15:0] == 16'h8000, "input 0 reads its code");

        // LEDs follow their slots; LED0..3 are lamps while unmapped
        q = {};  put16(q, 16'hF050);  put64(q, 64'h130);  put16(q, 16'hF057);  put64(q, 64'h131);
        transact(8'h02, q, 0, p);
        write1(16'h0030, 64'h40000000);
        write1(16'h0031, 64'h20000000);
        read1(16'hF050, d);
        check(d[31:16] == 16'hFFFF && d[8:0] == 9'h130, $sformatf("LED0 reads %08X", d));
        read1(16'hF057, d);
        check(d[31:16] == 16'h8080, $sformatf("LED7 reads %08X", d));
        #2000;
        check(led[1] == 1'b0 && led[0] == 1'b1, $sformatf("LEDs %b", led));

        // the button
        q = {};  put16(q, 16'hF040);  put64(q, 64'h132);              // -> slot 0x32, on
        transact(8'h02, q, 0, p);
        btn = 1'b0;
        #200000;
        read1(16'hF040, d);
        check(d[16] == 1'b1, $sformatf("button reads %08X", d));
        read1(16'h0032, d);
        check(d == 64'h40000000, $sformatf("slot of the button = %016X", d));
        btn = 1'b1;
        #200000;
        read1(16'h0032, d);
        check(d == 0, $sformatf("slot of the released button = %016X", d));

        // the accelerometer: AX -> slot 0x40, AZ -> slot 0x42; AY off (its slot written 0 first: an
        // unwritten slot is undefined in the simulation)
        write1(16'h0041, 0);
        q = {};  put16(q, 16'hF060);  put64(q, 64'h140);  put16(q, 16'hF062);  put64(q, 64'h142);
        transact(8'h02, q, 0, p);
        #400000;
        read1(16'hF063, d);
        check(d[7:0] == 8'h33 && d[9:8] == 2'b11 && d[17:16] == 0, $sformatf("accelerometer reads %08X", d));
        check(chip.regs[8'h23] == 8'h88 && chip.regs[8'h20] == 8'h97, "accelerometer set up");
        read1(16'hF060, d);
        check(recent(d[15:0], 0, 0) && d[31:16] >= 3, $sformatf("AX reads %08X, reading %0d", d, chip.n_read));
        read1(16'h0040, d);
        check(recent(d, 0, 1), $sformatf("slot of AX = %016X", d));
        read1(16'h0042, d);
        check(recent(d, 2, 1), $sformatf("slot of AZ = %016X", d));
        read1(16'h0041, d);
        check(d == 0, $sformatf("AY is off, its slot = %016X", d));
        q = {};  put16(q, 16'hF063);  put64(q, 64'h1);                // +-4 g
        transact(8'h02, q, 0, p);
        #300000;
        read1(16'hF063, d);
        check(d[17:16] == 2'd1 && chip.regs[8'h23] == 8'h98, $sformatf("full scale 4 g: %08X, CTRL_REG4 %02X", d, chip.regs[8'h23]));

        // the engine reset clears the outside world's maps
        transact(8'h05, {}, 0, p);
        read1(16'hF050, d);
        check(d[8:0] == 0, $sformatf("LED0 after reset %08X", d));
        write1(16'h0020, 0);
        write1(16'h0040, 0);
        #250000;
        read1(16'h0020, d);
        check(d == 0, $sformatf("input 3 still writes after reset: %016X", d));
        read1(16'h0040, d);
        check(d == 0, $sformatf("AX still writes after reset: %016X", d));
        transact(8'h01, {}, 0, p);

        // a long write list and a long block, to the largest payload
        q = {};
        for (int i = 0; i < 204; i++) begin put16(q, i & 127);  put64(q, 64'h1000 + i); end
        transact(8'h02, q, 0, p);
        q = {};  put16(q, 0);  put16(q, 128);
        transact(8'h04, q, 0, p);
        for (int i = 0; i < 128; i++)
            check(get(p, 4 * i, 4) == 32'h1000 + (i < 76 ? 128 : 0) + i, $sformatf("long list slot %0d", i));

        if (errors == 0) $display("ALL PASS");
        else $display("%0d FAILED", errors);
        $finish;
    end

    initial begin
        #200ms;
        $display("FAIL timeout");
        $finish;
    end
endmodule
