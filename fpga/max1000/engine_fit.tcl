# FANACOM on the MAX1000 (design 4.12): the serial engine on its own, placed and timed on the MAX 10
# 10M08 at 100 MHz with virtual pins, to see what it needs before the board's top level exists.
#   quartus_sh -t fpga/max1000/engine_fit.tcl
# Output: fpga/max1000/build/engine/ (Quartus project and reports)
package require ::quartus::project
package require ::quartus::flow
set here [file dirname [file normalize [info script]]]
set rtl  [file normalize [file join $here .. rtl]]
set out  [file join $here build engine]
file mkdir $out
cd $out
set sdc [open engine.sdc w]
puts $sdc "create_clock -name clk -period 10.000 \[get_ports clk\]"
close $sdc
project_new fanacom_engine -overwrite
set_global_assignment -name FAMILY "MAX 10"
set_global_assignment -name DEVICE 10M08SAU169C8G
set_global_assignment -name TOP_LEVEL_ENTITY ac_serial
set_global_assignment -name SYSTEMVERILOG_FILE [file join $rtl ac_serial.sv]
set_global_assignment -name SEARCH_PATH $rtl
set_global_assignment -name SDC_FILE engine.sdc
set_global_assignment -name NUM_PARALLEL_PROCESSORS ALL
# RAM contents (the sine) come with the configuration only in this mode of the MAX 10
set_global_assignment -name INTERNAL_FLASH_UPDATE_MODE "SINGLE IMAGE WITH ERAM"
set_global_assignment -name AUTO_SHIFT_REGISTER_RECOGNITION OFF
set_instance_assignment -name VIRTUAL_PIN ON -to *
set_instance_assignment -name VIRTUAL_PIN OFF -to clk
execute_flow -compile
project_close
