// FANACOM - a model of the ST LIS3DH accelerometer at its SPI pins, for the MAX1000's testbenches
// (design/max1000-accelerometer.md, T1 and T2). SPI mode 3: the model takes SDI on SPC's rising
// edge and changes SDO TV ns after SPC's falling edge (the datasheet allows up to 50 ns); it drives
// SDO from bit 8 of a read on, else 'z (pulled high, as a missing chip reads). The first byte: bit 7
// read, bit 6 the address counts up, bits 5..0 the address. Registers: WHO_AM_I (0x0F), CTRL_REG1
// (0x20), CTRL_REG4 (0x23), STATUS_REG (0x27, bit 3 ZYXDA), OUT_X_L .. OUT_Z_H (0x28 .. 0x2D). While
// CTRL_REG1 has a data rate, a new reading n comes every PERIOD ns: sample(n, axis); ZYXDA is set
// then and cleared by a read of OUT_Z_H; with BDU the output registers keep a reading until it has
// been read out, and a reading that comes while a transfer reads them waits for its end. The testbench reads `n_made` and `n_read` and checks the timing it records.
`timescale 1ns / 1ps

module lis3dh_model #(
    parameter real TV = 50.0,
    parameter real PERIOD = 30000.0,
    parameter real STAGGER = 3000.0,            // between the axes' updates within a reading
    parameter bit  PRESENT = 1'b1
) (
    input  logic cs,
    input  logic spc,
    input  logic sdi,
    output wire  sdo
);
    logic [7:0] regs [0:63];
    logic       drive = 1'b0, dout = 1'b1;
    assign sdo = (PRESENT && drive && !cs) ? dout : 1'bz;
    pullup (sdo);

    integer n_made = 0, n_read = 0, n_out = 0;  // readings made; read out (OUT_Z_H); in the registers
    integer n_late = 0;                         // readings whose ZYXDA came while a transfer read the outputs
    integer bad_timing = 0;
    realtime t_cs_fall = 0, t_last_rise = 0, t_rise = 0, t_fall = 0;
    logic first_fall = 1'b0;

    function automatic logic [15:0] sample(input integer n, input integer axis);
        sample = 16'(n * 16'h1357 + axis * 16'h4A31) & 16'hFFF0;     // 12 bits, left-justified
    endfunction

    initial begin
        for (int i = 0; i < 64; i++) regs[i] = 8'h00;
        regs[8'h0F] = 8'h33;
        regs[8'h20] = 8'h07;
    end

    // new readings while a data rate is set
    logic out_busy = 1'b0, waiting = 1'b0;      // a transfer reads OUT_*; a reading waits for its end
    // the axes one after the other, STAGGER apart, as the chip converts them; ZYXDA when all three are new
    task automatic put;
        integer m;
        begin
            m = n_made;
            if (!(regs[8'h23][7] && regs[8'h27][3])) begin   // BDU: a reading not yet read stays
                {regs[8'h29], regs[8'h28]} = sample(m, 0);
                #(STAGGER);
                {regs[8'h2B], regs[8'h2A]} = sample(m, 1);
                #(STAGGER);
                {regs[8'h2D], regs[8'h2C]} = sample(m, 2);
                n_out = m;
                if (out_busy) n_late = n_late + 1;       // ZYXDA set while a transfer reads the outputs
                regs[8'h27] = regs[8'h27] | 8'h08;
            end
        end
    endtask
    initial forever begin
        #(PERIOD);
        if (regs[8'h20][7:4] != 0) begin
            n_made = n_made + 1;
            if (regs[8'h23][7] && out_busy) waiting = 1'b1;
            else fork put(); join_none
        end
    end

    // one transfer
    integer     bit_n;
    logic [7:0] cmd, sh, w;
    logic [5:0] addr;
    always @(negedge cs) begin
        bit_n = 0;  drive = 1'b0;  t_cs_fall = $realtime;  first_fall = 1'b1;
    end
    always @(posedge cs) begin
        drive = 1'b0;
        out_busy = 1'b0;
        if (waiting) begin waiting = 1'b0;  fork put(); join_none end
        if ($realtime - t_last_rise < 20.0) bad_timing = bad_timing + 1;          // th(CS)
    end
    always @(negedge spc) if (!cs) begin
        if (first_fall && $realtime - t_cs_fall < 5.0) bad_timing = bad_timing + 1;   // tsu(CS)
        first_fall = 1'b0;
        if ($realtime - t_fall < 100.0 && t_fall > 0) bad_timing = bad_timing + 1;    // tc(SPC)
        t_fall = $realtime;
        if (bit_n >= 8 && cmd[7]) begin
            drive = 1'b1;
            dout <= #(TV) sh[7];
            sh = {sh[6:0], 1'b0};
        end
    end
    always @(posedge spc) if (!cs) begin
        t_last_rise = $realtime;
        if (bit_n < 8) begin
            cmd = {cmd[6:0], sdi};
            if (bit_n == 7) begin
                addr = cmd[5:0];
                if (cmd[7]) sh = regs[addr];
                if (cmd[7] && addr >= 6'h28 && addr <= 6'h2D) out_busy = 1'b1;
            end
        end else begin
            w = {w[6:0], sdi};
            if ((bit_n % 8) == 7) begin
                if (!cmd[7]) regs[addr] = w;
                else if (addr == 6'h2D) begin                   // OUT_Z_H read: the reading is out
                    regs[8'h27] = regs[8'h27] & ~8'h08;
                    n_read = n_out;
                end
                if (cmd[6]) addr = addr + 6'd1;
                if (cmd[7]) sh = regs[addr];
                if (cmd[7] && addr >= 6'h28 && addr <= 6'h2D) out_busy = 1'b1;
            end
        end
        bit_n = bit_n + 1;
    end
    always @(spc) if (cs && !spc) bad_timing = bad_timing + 1;                  // SPC high while idle
endmodule
