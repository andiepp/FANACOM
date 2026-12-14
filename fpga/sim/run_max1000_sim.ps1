# Runs the MAX1000 top level's protocol testbench (tb_max1000.sv) in xsim, with the models of the
# MAX 10's PLL and ADC (max1000_models.sv) in place of the hard blocks.
#   powershell -File fpga\sim\run_max1000_sim.ps1 [-Vivado <installation folder>]
param([string]$Vivado)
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

$work = "$sim\build_max1000"
New-Item -ItemType Directory -Force $work | Out-Null
Push-Location $work
try {
    $src = @("$root\fpga\rtl\ac_serial.sv", "$root\fpga\max1000\max1000_accel.sv", "$root\fpga\max1000\fanacom_max1000.sv",
             "$sim\max1000_models.sv", "$sim\lis3dh_model.sv", "$sim\tb_max1000.sv")
    & "$bin\xvlog.bat" -sv -i "$root\fpga\rtl" @src -nolog
    if ($LASTEXITCODE) { throw 'xvlog failed' }
    & "$bin\xelab.bat" tb_max1000 -s tb_max1000 -O3 -nolog -debug off
    if ($LASTEXITCODE) { throw 'xelab failed' }
    & "$bin\xsim.bat" tb_max1000 -R -nolog
}
finally { Pop-Location }
