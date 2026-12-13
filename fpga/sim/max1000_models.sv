// Simulation models of the MAX1000's hard blocks (fpga/max1000/max1000_ip.v): a 100 MHz clock that
// locks after 1 us, and an ADC that hands out one result every 2 us, input after input, with the
// codes the testbench sets in adc_code.
`timescale 1ns / 1ps

module max1000_pll (
    input  logic clk12,
    output logic adc_clk,
    output logic clk,
    output logic locked
);
    initial begin
        clk = 1'b0;  adc_clk = 1'b0;  locked = 1'b0;
        #1000 locked = 1'b1;
    end
    always #5 clk = !clk;
    always #50 adc_clk = !adc_clk;
endmodule

module max1000_adc (
    input  logic        clk,
    input  logic        rst,
    input  logic        adc_clk,
    input  logic        locked,
    output logic        s_valid,
    output logic [2:0]  s_input,
    output logic [15:0] s_raw
);
    logic [11:0] adc_code [0:7];                  // set by the testbench (hierarchically)
    initial for (int i = 0; i < 8; i++) adc_code[i] = 12'h800 + 12'(i * 100);
    logic [7:0] t = '0;
    logic [2:0] n = '0;
    always_ff @(posedge clk) begin
        s_valid <= 1'b0;
        t <= t == 8'd199 ? 8'd0 : t + 8'd1;
        if (t == 8'd199) begin
            s_valid <= 1'b1;
            s_input <= n;
            s_raw   <= {adc_code[n], 4'd0};
            n <= n + 3'd1;
        end
        if (rst) begin t <= '0;  n <= '0;  s_valid <= 1'b0; end
    end
endmodule
