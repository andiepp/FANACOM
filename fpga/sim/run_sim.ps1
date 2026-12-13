# Runs the engine's unit testbench in xsim against the vectors of tools/RtlVectors (design 7).
#   powershell -File fpga\sim\run_sim.ps1 [-Vectors] [-Scale 0.1]
# -Vectors regenerates the vector files first; -Scale shortens every phase (0.1 = a tenth of the frames).
# -Netlist simulates the routed netlist of fpga/syn/engine_ooc.tcl instead of the RTL.
# -Axi runs the same checks through the AXI4-Lite wrapper fanacom_top (slower: use a small -Scale).
# -Serial runs the entry board's serial engine ac_serial on its own vectors (vectors_serial, design 4.12).
# -Vivado is the Vivado 2023.2 installation; without it XILINX_VIVADO, then vivado on the PATH.
param([switch]$Vectors, [double]$Scale = 1, [switch]$Netlist, [switch]$Axi, [switch]$Serial, [string]$Vivado)
$ErrorActionPreference = 'Stop'
$sim = $PSScriptRoot
$root = Resolve-Path "$sim\..\.."
if (-not $Vivado) { $Vivado = $env:XILINX_VIVADO }
if (-not $Vivado) {
    $found = Get-Command vivado.bat, vivado -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($found) { $Vivado = Split-Path (Split-Path $found.Source) }
}
if (-not $Vivado -or -not (Test-Path "$Vivado\bin\xsim.bat")) { throw 'Vivado not found: give -Vivado <installation folder> or set XILINX_VIVADO' }
$bin = "$Vivado\bin"

$vdir = if ($Serial) { "$sim\vectors_serial" } else { "$sim\vectors" }
if ($Vectors -or -not (Test-Path "$vdir\vectors.lst")) {
    $va = @($Scale.ToString([Globalization.CultureInfo]::InvariantCulture))
    if ($Serial) { $va += '--serial' }
    dotnet run --project "$root\tools\RtlVectors" -c Release -- @va
    if ($LASTEXITCODE) { throw 'vector generation failed' }
}

$work = "$sim\build"
New-Item -ItemType Directory -Force $work | Out-Null
Push-Location $work
try {
    # the testbench opens vectors/vectors.lst relative to the run directory
    if (Test-Path vectors) { Remove-Item -Recurse -Force vectors }
    New-Item -ItemType Junction -Path vectors -Target $vdir | Out-Null
    if ($Netlist) {
        & "$bin\xvlog.bat" "$root\fpga\syn\build\ac_engine_funcsim.v" "$Vivado\data\verilog\src\glbl.v" -nolog
        if ($LASTEXITCODE) { throw 'xvlog failed' }
        & "$bin\xvlog.bat" -sv "$sim\tb_engine.sv" -nolog
        if ($LASTEXITCODE) { throw 'xvlog failed' }
        & "$bin\xelab.bat" tb_engine glbl -L unisims_ver -L secureip -s tb_engine -O3 -nolog -debug off
    } else {
        $src = @("$root\fpga\rtl\ac_engine.sv", "$sim\tb_engine.sv")
        $def = @()
        if ($Serial) { $src = @("$root\fpga\rtl\ac_serial.sv", "$sim\tb_engine.sv"); $def = @('-d', 'SERIAL') }
        if ($Axi) { $src += "$root\fpga\rtl\fanacom_top.v", "$sim\fanacom_xadc_sim.v"; $def = @('-d', 'AXI') }   # the XADC stand-in: fixed results
        & "$bin\xvlog.bat" -sv -i "$root\fpga\rtl" @def @src -nolog
        if ($LASTEXITCODE) { throw 'xvlog failed' }
        & "$bin\xelab.bat" tb_engine -s tb_engine -O3 -nolog -debug off
    }
    if ($LASTEXITCODE) { throw 'xelab failed' }
    & "$bin\xsim.bat" tb_engine -R -nolog
}
finally { Pop-Location }
