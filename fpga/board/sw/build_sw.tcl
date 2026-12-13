# Vitis (classic, XSCT) build of the ARM program (design 5).
#   xsct fpga/board/sw/build_sw.tcl
# Output: fpga/board/build/sw/fanacom_app/Debug/fanacom_app.elf

set here [file dirname [file normalize [info script]]]
set xsa  [file normalize [file join $here .. build hw fanacom.xsa]]
set ws   [file normalize [file join $here .. build sw]]

if {![file exists $xsa]} {
    error "missing $xsa, run fpga/board/build_hw.tcl first"
}

file delete -force $ws
file mkdir $ws
setws $ws

platform create -name fanacom_pf -hw $xsa -proc ps7_cortexa9_0 -os standalone
platform generate

app create -name fanacom_app -platform fanacom_pf -domain standalone_domain -template {Empty Application(C)} -lang c
importsources -name fanacom_app -path [file join $here src]
app config -name fanacom_app -set build-config release
app build -name fanacom_app

set elf [file join $ws fanacom_app Release fanacom_app.elf]
if {![file exists $elf]} {
    error "the build produced no ELF"
}
puts "BUILD: wrote $elf"
