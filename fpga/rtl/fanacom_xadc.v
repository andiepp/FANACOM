// FANACOM - the XADC as the analog inputs A0..A8 (design 4.10).
//
// Continuous sequence over the nine auxiliary channels the Arty Z7 brings out: A0..A5 single-ended
// (VAUX 1, 9, 6, 15, 5, 13; 0..3.3 V at the pin through the board's divider) and the pairs A6/A7,
// A8/A9, A10/A11 (VAUX 12, 0, 8; 0..1 V between the pins). Unipolar, no averaging, extended settling,
// ADCCLK = clk / 8 = 25 MHz: about 780 kS/s in all, 87 kS/s per input. At every end of conversion the
// result is read over the DRP and handed out with the number of the input (0..8) it belongs to.
// fpga/sim/fanacom_xadc_sim.v stands in for it in the testbench.
`timescale 1ns / 1ps

module fanacom_xadc (
    input  wire        clk,             // 200 MHz (DCLK)
    input  wire [8:0]  an_p,            // A0..A5, A6/A7, A8/A9, A10/A11
    input  wire [8:0]  an_n,
    output reg         s_valid = 1'b0,  // one clock: a new sample of input s_input
    output reg  [3:0]  s_input = 4'd0,
    output reg  [15:0] s_raw = 16'd0    // the 12-bit result in [15:4]
);
    wire [15:0] vauxp, vauxn;
    assign vauxp = {an_p[3], 1'b0, an_p[5], an_p[6], 2'b00, an_p[1], an_p[8], 1'b0, an_p[2], an_p[4], 3'b000, an_p[0], an_p[7]};
    assign vauxn = {an_n[3], 1'b0, an_n[5], an_n[6], 2'b00, an_n[1], an_n[8], 1'b0, an_n[2], an_n[4], 3'b000, an_n[0], an_n[7]};

    wire        eoc, drdy;
    wire [4:0]  channel;
    wire [15:0] dout;
    reg         den = 1'b0;
    reg  [6:0]  daddr = 7'd0;
    reg  [4:0]  ch = 5'd0;

    XADC #(
        .INIT_40(16'h0000),             // no averaging
        .INIT_41(16'h21AF),             // continuous sequence, calibration applied, alarms off
        .INIT_42(16'h0800),             // ADCCLK = DCLK / 8, both ADCs on
        .INIT_48(16'h0001),             // the sequence: calibration ...
        .INIT_49(16'hB363),             // ... and VAUX 0, 1, 5, 6, 8, 9, 12, 13, 15
        .INIT_4A(16'h0000), .INIT_4B(16'h0000),     // no averaging
        .INIT_4C(16'h0000), .INIT_4D(16'h0000),     // unipolar
        .INIT_4E(16'h0000), .INIT_4F(16'hB363),     // extended settling on the inputs
        .SIM_DEVICE("7SERIES")
    ) xadc (
        .DCLK(clk), .RESET(1'b0),
        .DADDR(daddr), .DEN(den), .DI(16'h0000), .DWE(1'b0), .DO(dout), .DRDY(drdy),
        .EOC(eoc), .CHANNEL(channel), .EOS(), .BUSY(), .JTAGBUSY(), .JTAGLOCKED(), .JTAGMODIFIED(),
        .ALM(), .OT(), .MUXADDR(),
        .VAUXP(vauxp), .VAUXN(vauxn), .VP(1'b0), .VN(1'b0),
        .CONVST(1'b0), .CONVSTCLK(1'b0));

    always @(posedge clk) begin
        den <= 1'b0;
        s_valid <= 1'b0;
        if (eoc) begin
            daddr <= {2'b00, channel};
            ch    <= channel;
            den   <= 1'b1;
        end
        if (drdy) begin
            s_raw <= dout;
            s_valid <= 1'b1;
            case (ch)
                5'd17: s_input <= 4'd0;     // VAUX1  A0
                5'd25: s_input <= 4'd1;     // VAUX9  A1
                5'd22: s_input <= 4'd2;     // VAUX6  A2
                5'd31: s_input <= 4'd3;     // VAUX15 A3
                5'd21: s_input <= 4'd4;     // VAUX5  A4
                5'd29: s_input <= 4'd5;     // VAUX13 A5
                5'd28: s_input <= 4'd6;     // VAUX12 A6/A7
                5'd16: s_input <= 4'd7;     // VAUX0  A8/A9
                5'd24: s_input <= 4'd8;     // VAUX8  A10/A11
                default: s_valid <= 1'b0;   // the calibration channel
            endcase
        end
    end
endmodule
