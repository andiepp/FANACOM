// FANACOM on the MAX1000: the MAX 10's hard blocks, for Quartus (the simulation has its own models in
// fpga/sim/max1000_models.sv).
//
// max1000_pll: 12 MHz in; c0 = 80 MHz for the ADC (the ADC takes its clock from a PLL's c0 only),
//              c1 = 100 MHz for the engine and everything else. Both make the VCO run at 1,200 MHz,
//              so the PLL locks from 6 to 13 MHz (with 10 MHz for the ADC the VCO would run at its
//              lowest, 600 MHz, and the range would start at 12.0 MHz, right at the crystal's own).
// max1000_adc: the analog inputs A0..A7 one after the other through the Modular ADC control core at
//              1 MSPS, the internal reference (3.3 V full scale). Each input is converted four times in
//              a row and the last result is kept, so that charge from the input before does not leak
//              into it. The board's pins reach the ADC's channels in another order (input n is channel
//              CH[n] below). A result goes out as s_valid with the input and its 12 bits scaled to 16.
`timescale 1ns / 1ps

module max1000_pll (
    input  wire clk12,
    output wire adc_clk,
    output wire clk,
    output wire locked
);
    wire [4:0] c;
    altpll #(
        .bandwidth_type          ("AUTO"),
        .clk0_divide_by          (3),
        .clk0_duty_cycle         (50),
        .clk0_multiply_by        (20),
        .clk0_phase_shift        ("0"),
        .clk1_divide_by          (3),
        .clk1_duty_cycle         (50),
        .clk1_multiply_by        (25),
        .clk1_phase_shift        ("0"),

        .compensate_clock        ("CLK1"),
        .inclk0_input_frequency  (83333),
        .intended_device_family  ("MAX 10"),
        .lpm_type                ("altpll"),
        .operation_mode          ("NORMAL"),
        .pll_type                ("AUTO"),
        .port_areset             ("PORT_UNUSED"),
        .port_inclk0             ("PORT_USED"),
        .port_inclk1             ("PORT_UNUSED"),
        .port_locked             ("PORT_USED"),
        .port_clk0               ("PORT_USED"),
        .port_clk1               ("PORT_USED"),
        .port_clk2               ("PORT_UNUSED"),
        .port_clk3               ("PORT_UNUSED"),
        .port_clk4               ("PORT_UNUSED"),
        .width_clock             (5)
    ) pll (
        .inclk  ({1'b0, clk12}),
        .clk    (c),
        .locked (locked)
    );
    assign adc_clk = c[0];
    assign clk     = c[1];
endmodule

module max1000_adc (
    input  wire        clk,
    input  wire        rst,
    input  wire        adc_clk,
    input  wire        locked,
    output reg         s_valid,
    output reg  [2:0]  s_input,
    output reg  [15:0] s_raw
);
    // the channel of input n
    function [4:0] chan_of(input [2:0] n);
        case (n)
            3'd0: chan_of = 5'd8;
            3'd1: chan_of = 5'd2;
            3'd2: chan_of = 5'd5;
            3'd3: chan_of = 5'd1;
            3'd4: chan_of = 5'd3;
            3'd5: chan_of = 5'd4;
            3'd6: chan_of = 5'd7;
            default: chan_of = 5'd6;
        endcase
    endfunction
    function [2:0] input_of(input [4:0] ch);
        case (ch)
            5'd8: input_of = 3'd0;
            5'd2: input_of = 3'd1;
            5'd5: input_of = 3'd2;
            5'd1: input_of = 3'd3;
            5'd3: input_of = 3'd4;
            5'd4: input_of = 3'd5;
            5'd7: input_of = 3'd6;
            default: input_of = 3'd7;
        endcase
    endfunction

    reg  [2:0]  n = 3'd0;
    reg  [1:0]  rep = 2'd0;
    wire        cmd_ready, rsp_valid, rsp_eop;
    wire [4:0]  rsp_channel;
    wire [11:0] rsp_data;
    always @(posedge clk) begin
        if (cmd_ready) begin
            rep <= rep + 2'd1;
            if (rep == 2'd3) n <= n + 3'd1;
        end
        s_valid <= rsp_valid && rsp_eop && rsp_channel >= 5'd1 && rsp_channel <= 5'd8;
        s_input <= input_of(rsp_channel);
        s_raw   <= {rsp_data, 4'd0};
        if (rst) begin
            n <= 3'd0;  rep <= 2'd0;  s_valid <= 1'b0;
        end
    end

    altera_modular_adc_control #(
        .clkdiv                          (5),        // 80 MHz in, 1 MHz ADC clock (1 MSPS)
        .tsclkdiv                        (1),
        .tsclksel                        (1),
        .prescalar                       (0),
        .refsel                          (1),        // the internal reference
        .device_partname_fivechar_prefix ("10M08"),
        .is_this_first_or_second_adc     (1),
        .analog_input_pin_mask           (255),      // CH1..CH8
        .hard_pwd                        (0),
        .dual_adc_mode                   (0),
        .enable_usr_sim                  (0)
    ) ctrl (
        .clk               (clk),
        .rst_n             (!rst),
        .clk_in_pll_c0     (adc_clk),
        .clk_in_pll_locked (locked),
        .cmd_valid         (1'b1),
        .cmd_channel       (chan_of(n)),
        .cmd_sop           (rep == 2'd0),
        .cmd_eop           (rep == 2'd3),
        .sync_ready        (1'b0),
        .cmd_ready         (cmd_ready),
        .rsp_valid         (rsp_valid),
        .rsp_channel       (rsp_channel),
        .rsp_data          (rsp_data),
        .rsp_sop           (),
        .rsp_eop           (rsp_eop),
        .sync_valid        ()
    );
endmodule
