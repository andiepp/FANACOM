# Out-of-context build of the engine alone for the Zynq-7020 (Arty Z7-20): synthesis, placement and
# routing with a 200 MHz clock, then timing and utilization reports (design 9: the 200 MHz risk).
#   vivado -mode batch -nolog -nojournal -source fpga/syn/engine_ooc.tcl [-tclargs <period ns>]
set here [file dirname [file normalize [info script]]]
set rtl  [file normalize "$here/../rtl"]
set out  [file normalize "$here/build"]
set period 5.0
if {[llength $argv] > 0} { set period [lindex $argv 0] }
file mkdir $out

read_verilog -sv "$rtl/ac_engine.sv"
synth_design -top ac_engine -part xc7z020clg400-1 -mode out_of_context -include_dirs $rtl
create_clock -name clk -period $period [get_ports clk]
opt_design
place_design -directive ExtraTimingOpt
phys_opt_design -directive AggressiveExplore
route_design -directive AggressiveExplore
# a last pass on the routed design if a path is still short of time
if {[get_property SLACK [get_timing_paths -max_paths 1 -nworst 1 -setup]] < 0} { phys_opt_design -directive AggressiveExplore }
report_timing_summary -max_paths 5 -file "$out/timing.rpt"
report_utilization -file "$out/utilization.rpt"
report_utilization -hierarchical -file "$out/utilization_hier.rpt"
write_checkpoint -force "$out/engine_routed.dcp"
# the routed netlist for a functional simulation with the same testbench (run_sim.ps1 -Netlist)
write_verilog -force -mode funcsim "$out/ac_engine_funcsim.v"
set wns [get_property SLACK [get_timing_paths -max_paths 1 -nworst 1 -setup]]
puts "RESULT period $period ns WNS $wns ns"
