# FANACOM on the Arty Z7-20 (design 4.9, 4.10): Zynq PS (board preset) and the engine (fanacom_top, module
# reference) on M_AXI_GP0. The PS side of the bus runs at 100 MHz (FCLK0), the engine at 200 MHz (FCLK1);
# the AXI interconnect between them converts the clock.
#
#   vivado -mode batch -nojournal -nolog -source fpga/board/build_hw.tcl
# Output: fpga/board/build/hw/fanacom.bit and fanacom.xsa

set part       xc7z020clg400-1
set board_part digilentinc.com:arty-z7-20:part0:1.1
set axi_mhz    100
set engine_mhz 200
set axi_base   0x43C00000
set here       [file dirname [file normalize [info script]]]
set rtl        [file normalize [file join $here .. rtl]]
set out_dir    [file join $here build hw]

file mkdir $out_dir
create_project fanacom [file join $out_dir proj] -part $part -force
set_property board_part $board_part [current_project]
add_files -norecurse [list [file join $rtl fanacom_top.v] [file join $rtl fanacom_xadc.v] [file join $rtl ac_engine.sv] [file join $rtl ac_sine_table.svh]]
set_property file_type {Verilog Header} [get_files ac_sine_table.svh]
set_property include_dirs $rtl [current_fileset]
add_files -fileset constrs_1 -norecurse [file join $here pins.xdc]
update_compile_order -fileset sources_1

create_bd_design system

create_bd_cell -type ip -vlnv xilinx.com:ip:processing_system7 ps7
apply_bd_automation -rule xilinx.com:bd_rule:processing_system7 \
    -config {make_external "FIXED_IO, DDR" apply_board_preset "1" Master "Disable" Slave "Disable"} \
    [get_bd_cells ps7]
set_property -dict [list \
    CONFIG.PCW_FPGA0_PERIPHERAL_FREQMHZ $axi_mhz \
    CONFIG.PCW_EN_CLK1_PORT 1 \
    CONFIG.PCW_FPGA1_PERIPHERAL_FREQMHZ $engine_mhz \
    CONFIG.PCW_USE_M_AXI_GP0 1] [get_bd_cells ps7]

create_bd_cell -type module -reference fanacom_top fanacom
set_property CONFIG.CLK_HZ [expr {$engine_mhz * 1000000}] [get_bd_cells fanacom]

create_bd_cell -type ip -vlnv xilinx.com:ip:axi_interconnect axi_ic
set_property CONFIG.NUM_MI 1 [get_bd_cells axi_ic]
create_bd_cell -type ip -vlnv xilinx.com:ip:proc_sys_reset rst_axi
create_bd_cell -type ip -vlnv xilinx.com:ip:proc_sys_reset rst_engine

set clk_axi    [get_bd_pins ps7/FCLK_CLK0]
set clk_engine [get_bd_pins ps7/FCLK_CLK1]
connect_bd_net $clk_axi [get_bd_pins ps7/M_AXI_GP0_ACLK] [get_bd_pins axi_ic/ACLK] [get_bd_pins axi_ic/S00_ACLK] \
    [get_bd_pins rst_axi/slowest_sync_clk]
connect_bd_net $clk_engine [get_bd_pins axi_ic/M00_ACLK] [get_bd_pins fanacom/s_axi_aclk] \
    [get_bd_pins rst_engine/slowest_sync_clk]
connect_bd_net [get_bd_pins ps7/FCLK_RESET0_N] [get_bd_pins rst_axi/ext_reset_in] [get_bd_pins rst_engine/ext_reset_in]
connect_bd_net [get_bd_pins rst_axi/interconnect_aresetn] [get_bd_pins axi_ic/ARESETN]
connect_bd_net [get_bd_pins rst_axi/peripheral_aresetn] [get_bd_pins axi_ic/S00_ARESETN]
connect_bd_net [get_bd_pins rst_engine/peripheral_aresetn] [get_bd_pins axi_ic/M00_ARESETN] [get_bd_pins fanacom/s_axi_aresetn]
connect_bd_intf_net [get_bd_intf_pins ps7/M_AXI_GP0] [get_bd_intf_pins axi_ic/S00_AXI]
connect_bd_intf_net [get_bd_intf_pins axi_ic/M00_AXI] [get_bd_intf_pins fanacom/s_axi]

assign_bd_address
foreach seg [get_bd_addr_segs -of_objects [get_bd_addr_spaces ps7/Data]] {
    set_property offset $axi_base $seg
    set_property range 1M $seg
}

create_bd_port -dir O -from 3 -to 0 led
connect_bd_net [get_bd_ports led] [get_bd_pins fanacom/led]
# the outside world (design 4.10): XADC inputs, sigma-delta outputs, comparator pins
create_bd_port -dir I -from 8 -to 0 an_p
create_bd_port -dir I -from 8 -to 0 an_n
create_bd_port -dir O -from 3 -to 0 dac
create_bd_port -dir O -from 3 -to 0 cmp
create_bd_port -dir I -from 1 -to 0 sw
create_bd_port -dir I -from 3 -to 0 btn
create_bd_port -dir O -from 5 -to 0 rgb
foreach p {an_p an_n dac cmp sw btn rgb} { connect_bd_net [get_bd_ports $p] [get_bd_pins fanacom/$p] }

validate_bd_design
save_bd_design

add_files -norecurse [make_wrapper -files [get_files system.bd] -top]
set_property top system_wrapper [current_fileset]

# the engine met 200 MHz out of context with these directives (fpga/syn/engine_ooc.tcl)
set_property STEPS.PLACE_DESIGN.ARGS.DIRECTIVE ExtraTimingOpt [get_runs impl_1]
set_property STEPS.PHYS_OPT_DESIGN.IS_ENABLED true [get_runs impl_1]
set_property STEPS.PHYS_OPT_DESIGN.ARGS.DIRECTIVE AggressiveExplore [get_runs impl_1]
set_property STEPS.ROUTE_DESIGN.ARGS.DIRECTIVE AggressiveExplore [get_runs impl_1]
set_property STEPS.POST_ROUTE_PHYS_OPT_DESIGN.IS_ENABLED true [get_runs impl_1]
set_property STEPS.POST_ROUTE_PHYS_OPT_DESIGN.ARGS.DIRECTIVE AggressiveExplore [get_runs impl_1]

launch_runs impl_1 -to_step write_bitstream -jobs 4
wait_on_run impl_1

if {[get_property PROGRESS [get_runs impl_1]] ne "100%"} {
    error "Implementation failed, see [file join $out_dir proj fanacom.runs impl_1]"
}

open_run impl_1
set wns [get_property SLACK [get_timing_paths -max_paths 1 -nworst 1 -setup]]
set whs [get_property SLACK [get_timing_paths -max_paths 1 -nworst 1 -hold]]
puts "BUILD: worst setup slack $wns ns, worst hold slack $whs ns"
report_utilization    -file [file join $out_dir utilization.rpt]
report_timing_summary -max_paths 10 -file [file join $out_dir timing_summary.rpt]
if {$wns < 0 || $whs < 0} {
    error "Timing not met (WNS $wns ns, WHS $whs ns), see [file join $out_dir timing_summary.rpt]"
}

file copy -force [file join $out_dir proj fanacom.runs impl_1 system_wrapper.bit] [file join $out_dir fanacom.bit]
write_hw_platform -fixed -include_bit -force [file join $out_dir fanacom.xsa]
puts "BUILD: wrote [file join $out_dir fanacom.bit] and fanacom.xsa"
