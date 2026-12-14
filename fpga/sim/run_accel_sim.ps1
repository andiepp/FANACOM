# Runs test T1 of design/max1000-accelerometer.md: the MAX1000's accelerometer unit (max1000_accel.sv)
# against the LIS3DH model (lis3dh_model.sv), in xsim.
#   powershell -File fpga\sim\run_accel_sim.ps1 [-Tv <ns>] [-Vivado <installation folder>]
# -Tv: the chip's delay from SPC's falling edge to SDO (default 50 ns, the datasheet's largest).
param([double]$Tv = 50, [string]$Vivado)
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

$work = "$sim\build_accel"
New-Item -ItemType Directory -Force $work | Out-Null
Push-Location $work
try {
    # the delay as a define in a file of its own: Vivado's .bat launchers break arguments with "="
    Set-Content -Encoding ascii tv_define.sv ('`define TV ' + $Tv.ToString([Globalization.CultureInfo]::InvariantCulture) + "`n")
    $src = @("tv_define.sv", "$root\fpga\max1000\max1000_accel.sv", "$sim\lis3dh_model.sv", "$sim\tb_accel.sv")
    & "$bin\xvlog.bat" -sv @src -nolog
    if ($LASTEXITCODE) { throw 'xvlog failed' }
    & "$bin\xelab.bat" tb_accel -s tb_accel -nolog -debug off
    if ($LASTEXITCODE) { throw 'xelab failed' }
    & "$bin\xsim.bat" tb_accel -R -nolog
}
finally { Pop-Location }
