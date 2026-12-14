# FANACOM on the MAX1000 (design 4.12): the whole board, the serial engine with the protocol in logic.
#   quartus_sh -t fpga/max1000/build_max1000.tcl
# Output: fpga/max1000/build/board/output_files/fanacom_max1000.sof (a JTAG load into the FPGA's RAM:
# the configuration flash keeps what it holds), and the Quartus reports beside it.
package require ::quartus::project
package require ::quartus::flow
set here [file dirname [file normalize [info script]]]
set rtl  [file normalize [file join $here .. rtl]]
set out  [file join $here build board]
file mkdir $out
cd $out
project_new fanacom_max1000 -overwrite
set_global_assignment -name FAMILY "MAX 10"
set_global_assignment -name DEVICE 10M08SAU169C8G
set_global_assignment -name TOP_LEVEL_ENTITY fanacom_max1000
set_global_assignment -name PROJECT_OUTPUT_DIRECTORY output_files
set_global_assignment -name VCCA_USER_VOLTAGE 3.3V
set_global_assignment -name NOMINAL_CORE_SUPPLY_VOLTAGE 3.0V
set_global_assignment -name STRATIX_DEVICE_IO_STANDARD "3.3-V LVTTL"
set_global_assignment -name RESERVE_ALL_UNUSED_PINS_WEAK_PULLUP "AS INPUT TRI-STATED"
set_global_assignment -name NUM_PARALLEL_PROCESSORS ALL
# RAM contents (the sine) come with the configuration only in this mode of the MAX 10
set_global_assignment -name INTERNAL_FLASH_UPDATE_MODE "SINGLE IMAGE WITH ERAM"
set_global_assignment -name AUTO_SHIFT_REGISTER_RECOGNITION OFF
# 95 % full: the fitter needs its effort for 100 MHz at 85 C
set_global_assignment -name OPTIMIZATION_MODE "HIGH PERFORMANCE EFFORT"
set_global_assignment -name PHYSICAL_SYNTHESIS_COMBO_LOGIC ON
set_global_assignment -name PHYSICAL_SYNTHESIS_REGISTER_DUPLICATION ON
set_global_assignment -name PHYSICAL_SYNTHESIS_REGISTER_RETIMING ON
set_global_assignment -name PHYSICAL_SYNTHESIS_EFFORT EXTRA
# seed 3 meets 100 MHz at 85 C with the accelerometer (98 % full); FIT_SEED tries another
set seed 3
if {[info exists ::env(FIT_SEED)]} { set seed $::env(FIT_SEED) }
set_global_assignment -name SEED $seed

set_global_assignment -name SYSTEMVERILOG_FILE [file join $rtl ac_serial.sv]
set_global_assignment -name SYSTEMVERILOG_FILE [file join $here max1000_accel.sv]
set_global_assignment -name SYSTEMVERILOG_FILE [file join $here fanacom_max1000.sv]
set_global_assignment -name VERILOG_FILE [file join $here max1000_ip.v]
set_global_assignment -name SEARCH_PATH $rtl
# the Modular ADC control core, used in place from the Quartus installation
set adcip [file normalize [file join $::quartus(quartus_rootpath) .. ip altera altera_modular_adc control]]
foreach f {altera_modular_adc_control.v altera_modular_adc_control_fsm.v altera_modular_adc_control_avrg_fifo.v
           chsel_code_converter_sw_to_hw.v fiftyfivenm_adcblock_primitive_wrapper.v fiftyfivenm_adcblock_top_wrapper.v} {
    set_global_assignment -name VERILOG_FILE [file join $adcip $f]
}
set_global_assignment -name SDC_FILE [file join $adcip altera_modular_adc_control.sdc]
set_global_assignment -name SDC_FILE [file join $here fanacom_max1000.sdc]

# pins (TEI0001): the board's own (with the LIS3DH accelerometer's SPI), and the header's D8..D13
set pins {
    CLK12M   H6     USER_BTN E6     UART_TXD B4     UART_RXD A4
    LED[0]   A8     LED[1]   A9     LED[2]   A11    LED[3]   A10
    LED[4]   B10    LED[5]   C9     LED[6]   C10    LED[7]   D8
    DAC[0]   J13    DAC[1]   K11    DAC[2]   K12    DAC[3]   J10
    CMP[0]   H10    CMP[1]   H13
    SEN_CS   L5     SEN_SPC  J6     SEN_SDI  J7     SEN_SDO  K5
}
foreach {sig pin} $pins {
    set_location_assignment PIN_$pin -to $sig
    set_instance_assignment -name IO_STANDARD "3.3-V LVTTL" -to $sig
}
set_instance_assignment -name IO_STANDARD "3.3 V SCHMITT TRIGGER" -to USER_BTN
export_assignments

if {[catch {execute_flow -compile} err]} {
    puts "ERROR: compile failed: $err"
    project_close
    exit 1
}
project_close
puts "BUILD OK: [file join $out output_files fanacom_max1000.sof]"
