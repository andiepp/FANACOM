# Configure the PL, initialise the PS and start the ARM program over JTAG (volatile: gone at power-off).
#   xsct fpga/board/sw/run.tcl
# JP4 must be on JTAG: with JP4 on QSPI a program in the flash boots first and ps7_init fails.

set here [file dirname [file normalize [info script]]]
set bit  [file normalize [file join $here .. build hw fanacom.bit]]
set init [file normalize [file join $here .. build sw fanacom_pf hw ps7_init.tcl]]
set elf  [file normalize [file join $here .. build sw fanacom_app Release fanacom_app.elf]]

foreach f [list $bit $init $elf] {
    if {![file exists $f]} {
        error "missing $f, build hw and sw first"
    }
}

connect

targets -set -nocase -filter {name =~ "APU*"}
rst -system
after 1000
fpga -file $bit

targets -set -nocase -filter {name =~ "APU*"}
source $init
ps7_init
ps7_post_config

targets -set -nocase -filter {name =~ "*A9*#0"}
rst -processor
dow $elf
con
puts "RUN: started [file tail $elf]"

disconnect
