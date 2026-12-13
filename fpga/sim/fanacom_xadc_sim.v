// Stands in for fpga/rtl/fanacom_xadc.v in the testbench: input n gives the fixed result
// 0x1000 * (n + 1) + 0x0123, one input every 64 clocks, in turn.
`timescale 1ns / 1ps

module fanacom_xadc (
    input  wire        clk,
    input  wire [8:0]  an_p,
    input  wire [8:0]  an_n,
    output reg         s_valid = 1'b0,
    output reg  [3:0]  s_input = 4'd0,
    output reg  [15:0] s_raw = 16'd0
);
    reg [5:0] t = 6'd0;
    reg [3:0] n = 4'd0;
    always @(posedge clk) begin
        t <= t + 1;
        s_valid <= 1'b0;
        if (t == 6'd63) begin
            s_valid <= 1'b1;
            s_input <= n;
            s_raw   <= 16'h1000 * (n + 1) + 16'h0123;
            n <= (n == 4'd8) ? 4'd0 : n + 1;
        end
    end
endmodule
