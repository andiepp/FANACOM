// FANACOM - the engine as an AXI4-Lite slave for the Zynq (design 4.9).
//
// The engine's 64-bit registers sit at byte address 8 x (engine address): the low word at +0, the high
// word at +4. Writing the high word sends both words to the engine; reading the low word reads the
// engine and keeps the high word for a following read at +4. Engine addresses that take 32 bits or
// fewer still need the high-word write (0 is fine) to happen. From byte address 0x80000 on, the
// wrapper's own registers:
//
//   0x80000  read: 0x46414E41 ("FANA")       0x80004  read: wrapper version
//   0x80008  read: engine clock in Hz        0x8000C  write 1: reset the engine
//
// LD0..LD3 show the mode of the last frame (IC, OP, HOLD) and an overload, as an analog computer's
// lamps do. One clock for the AXI side and the engine: the block design puts a clock converter in
// front of it.
`timescale 1ns / 1ps

module fanacom_top #(
    parameter integer CLK_HZ = 200000000
) (
    (* X_INTERFACE_INFO = "xilinx.com:signal:clock:1.0 s_axi_aclk CLK" *)
    (* X_INTERFACE_PARAMETER = "ASSOCIATED_BUSIF s_axi, ASSOCIATED_RESET s_axi_aresetn" *)
    input  wire        s_axi_aclk,
    (* X_INTERFACE_INFO = "xilinx.com:signal:reset:1.0 s_axi_aresetn RST" *)
    (* X_INTERFACE_PARAMETER = "POLARITY ACTIVE_LOW" *)
    input  wire        s_axi_aresetn,
    input  wire [19:0] s_axi_awaddr,
    input  wire [2:0]  s_axi_awprot,
    input  wire        s_axi_awvalid,
    output reg         s_axi_awready,
    input  wire [31:0] s_axi_wdata,
    input  wire [3:0]  s_axi_wstrb,
    input  wire        s_axi_wvalid,
    output reg         s_axi_wready,
    output wire [1:0]  s_axi_bresp,
    output reg         s_axi_bvalid,
    input  wire        s_axi_bready,
    input  wire [19:0] s_axi_araddr,
    input  wire [2:0]  s_axi_arprot,
    input  wire        s_axi_arvalid,
    output reg         s_axi_arready,
    output reg  [31:0] s_axi_rdata,
    output wire [1:0]  s_axi_rresp,
    output reg         s_axi_rvalid,
    input  wire        s_axi_rready,
    output reg  [3:0]  led
);
    localparam [31:0] ID = 32'h46414E41, VERSION = 32'h00010000;

    wire clk = s_axi_aclk;
    reg  soft_rst = 1'b0;
    reg  bus_rst = 1'b1;                  // the AXI side: only the system reset
    reg  rst = 1'b1;                      // the engine: also the reset register
    always @(posedge clk) begin
        bus_rst <= !s_axi_aresetn;
        rst     <= !s_axi_aresetn || soft_rst;
    end

    assign s_axi_bresp = 2'b00;
    assign s_axi_rresp = 2'b00;

    // ---- the engine ------------------------------------------------------------------------------
    reg         wr_valid = 1'b0;
    wire        wr_ready;
    reg  [15:0] wr_addr = 16'd0;
    reg  [63:0] wr_data = 64'd0;
    reg         rd_en = 1'b0;
    reg  [15:0] rd_addr = 16'd0;
    wire        rd_valid;
    wire [63:0] rd_data;
    wire        idle, frame_done, ovl;
    wire [1:0]  mode;

    ac_engine engine (
        .clk(clk), .rst(rst),
        .wr_valid(wr_valid), .wr_ready(wr_ready), .wr_addr(wr_addr), .wr_data(wr_data),
        .rd_en(rd_en), .rd_addr(rd_addr), .rd_valid(rd_valid), .rd_data(rd_data),
        .idle(idle), .frame_done(frame_done), .mode_o(mode), .ovl_o(ovl));

    always @(posedge clk)
        led <= {ovl, mode == 2'd2, mode == 2'd1, mode == 2'd0};

    // ---- writes: address and data together, one at a time -----------------------------------------
    reg  [31:0] lo = 32'd0;
    always @(posedge clk) begin
        s_axi_awready <= 1'b0;
        s_axi_wready  <= 1'b0;
        soft_rst      <= 1'b0;
        if (wr_valid && wr_ready) begin
            wr_valid     <= 1'b0;
            s_axi_bvalid <= 1'b1;
        end
        if (s_axi_bvalid && s_axi_bready)
            s_axi_bvalid <= 1'b0;
        if (s_axi_awvalid && s_axi_wvalid && !s_axi_awready && !s_axi_bvalid && !wr_valid && !bus_rst && !rst) begin
            s_axi_awready <= 1'b1;
            s_axi_wready  <= 1'b1;
            if (s_axi_awaddr[19]) begin
                if (s_axi_awaddr[3:2] == 2'd3 && s_axi_wdata[0])
                    soft_rst <= 1'b1;
                s_axi_bvalid <= 1'b1;
            end else if (!s_axi_awaddr[2]) begin
                lo <= s_axi_wdata;
                s_axi_bvalid <= 1'b1;
            end else begin
                wr_addr  <= s_axi_awaddr[18:3];
                wr_data  <= {s_axi_wdata, lo};
                wr_valid <= 1'b1;            // the response follows when the queue takes it
            end
        end
        if (bus_rst) begin
            wr_valid <= 1'b0;
            s_axi_bvalid <= 1'b0;
        end
    end

    // ---- reads ------------------------------------------------------------------------------------
    reg  [31:0] hi = 32'd0;
    reg         r_wait = 1'b0;           // an engine read is under way
    always @(posedge clk) begin
        s_axi_arready <= 1'b0;
        rd_en <= 1'b0;
        if (s_axi_rvalid && s_axi_rready)
            s_axi_rvalid <= 1'b0;
        if (r_wait && rd_valid) begin
            r_wait <= 1'b0;
            s_axi_rdata  <= rd_data[31:0];
            hi           <= rd_data[63:32];
            s_axi_rvalid <= 1'b1;
        end
        if (s_axi_arvalid && !s_axi_arready && !s_axi_rvalid && !r_wait && !bus_rst && !rst) begin
            s_axi_arready <= 1'b1;
            if (s_axi_araddr[19]) begin
                case (s_axi_araddr[3:2])
                    2'd0: s_axi_rdata <= ID;
                    2'd1: s_axi_rdata <= VERSION;
                    2'd2: s_axi_rdata <= CLK_HZ;
                    default: s_axi_rdata <= 32'd0;
                endcase
                s_axi_rvalid <= 1'b1;
            end else if (s_axi_araddr[2]) begin
                s_axi_rdata  <= hi;
                s_axi_rvalid <= 1'b1;
            end else begin
                rd_addr <= s_axi_araddr[18:3];
                rd_en   <= 1'b1;
                r_wait  <= 1'b1;
            end
        end
        if (bus_rst) begin
            r_wait <= 1'b0;
            s_axi_rvalid <= 1'b0;
        end
    end
endmodule
