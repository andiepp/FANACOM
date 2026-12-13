# FANACOM on the MAX1000 (decision D9): fit study. Synthesises the engine for the MAX 10 10M08 and
# reports what it needs; nothing is placed on the board.
#   quartus_sh -t fpga/max1000/fit_study.tcl [top] [device]
# Output: fpga/max1000/build/fit/ (Quartus project and reports)
package require ::quartus::project
package require ::quartus::flow
set here [file dirname [file normalize [info script]]]
set rtl  [file normalize [file join $here .. rtl]]
set top  [expr {[llength $argv] > 0 ? [lindex $argv 0] : "ac_engine"}]
set out  [file join $here build fit]
file mkdir $out
cd $out
project_new fanacom_fit -overwrite
set_global_assignment -name FAMILY "MAX 10"
set_global_assignment -name DEVICE [expr {[llength $argv] > 1 ? [lindex $argv 1] : "10M08SAU169C8G"}]
set_global_assignment -name TOP_LEVEL_ENTITY $top
set_global_assignment -name SYSTEMVERILOG_FILE [file join $out ac_engine_q.sv]
set_global_assignment -name SEARCH_PATH $rtl
set_global_assignment -name NUM_PARALLEL_PROCESSORS ALL
set_global_assignment -name OPTIMIZATION_MODE "AGGRESSIVE AREA"
set_instance_assignment -name VIRTUAL_PIN ON -to *
execute_module -tool map
project_close
