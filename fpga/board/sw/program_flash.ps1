# Writes BOOT.bin into the Arty Z7's 16 MB QSPI flash over JTAG and verifies it (design 4.11).
#   .\program_flash.ps1 [-Vitis <Vitis 2023.2 bin folder>] [-Image BOOT.bin] [-Fsbl fsbl.elf]
# JP4 on JTAG while it runs (about 2 to 3 minutes); then JP4 on QSPI and switch the board off and on:
# it boots FANACOM from the flash. The flash keeps a startup patch at 0xF00000, which this leaves alone
# (the image ends far below it).
param([string]$Vitis, [string]$Image, [string]$Fsbl)
$ErrorActionPreference = 'Stop'
# BOOT.bin and fsbl.elf beside this script (the release's board archive), else the build folder
$boot = if (Test-Path (Join-Path $PSScriptRoot 'BOOT.bin')) { $PSScriptRoot } else { Join-Path $PSScriptRoot '..\build\boot' }
if (-not $Image) { $Image = Join-Path $boot 'BOOT.bin' }
if (-not $Fsbl) { $Fsbl = Join-Path $boot 'fsbl.elf' }
foreach ($f in $Image, $Fsbl) {
    if (-not (Test-Path $f)) { throw "missing $f, run build_boot.ps1 first" }
}
if ((Get-Item $Image).Length -ge 0xF00000) { throw 'the boot image would reach the startup patch at 0xF00000' }
if (-not $Vitis) {
    $Vitis = @($env:XILINX_VITIS) + (Get-PSDrive -PSProvider FileSystem | ForEach-Object { Join-Path $_.Root 'Xilinx\Vitis\2023.2' }) |
        Where-Object { $_ -and (Test-Path (Join-Path $_ 'bin\program_flash.bat')) } | ForEach-Object { Join-Path $_ 'bin' } | Select-Object -First 1
    if (-not $Vitis) { throw 'Vitis 2023.2 not found: give -Vitis <Vitis folder>\bin' }
}

# program_flash ends with exit code 0 even when it failed, so its output decides; it prints thousands of
# lines: the phases are shown, the whole output goes to a log
$log = Join-Path $env:TEMP 'fanacom_program_flash.log'
Write-Host ("FLASH: {0} ({1:N1} MB) into the QSPI flash, then verified; keep JP4 on JTAG" -f (Split-Path $Image -Leaf), ((Get-Item $Image).Length / 1MB))
$start = Get-Date
$phase = 'start'
$shown = ''
$lines = New-Object System.Collections.Generic.List[string]
$ErrorActionPreference = 'Continue'
& (Join-Path $Vitis 'program_flash.bat') -f $Image -offset 0 -flash_type qspi-x4-single -fsbl $Fsbl -verify 2>&1 | ForEach-Object {
    $line = "$_"
    $lines.Add($line)
    $step = $null
    if ($line -match 'Performing (\w+) Operation') { $phase = $Matches[1].ToLower(); $step = "$phase 0%" }
    elseif ($line -match '(\w+) Operation successful') { $step = "$($Matches[1].ToLower()) done" }
    elseif ($line -match '^ERROR|Operation Failed') { $step = $line }
    elseif ($line -match '(?:^|\s|>)(\d{1,3})%') { $step = "$phase $($Matches[1])%" }
    if ($step -and $step -ne $shown) {
        $shown = $step
        Write-Host ("  {0,4:N0} s  {1}" -f ((Get-Date) - $start).TotalSeconds, $step)
    }
}
$code = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
$lines | Set-Content -Encoding UTF8 $log
if ($code -or ($lines -match '^ERROR|Operation Failed') -or -not ($lines -match 'Verify Operation successful')) {
    $lines | Where-Object { $_ -notmatch '^ECHO ' } | Select-Object -Last 30 | Write-Host
    throw "program_flash failed (JP4 on JTAG?); the whole output is in $log"
}
Write-Host ("FLASH: written and verified in {0:N0} s; now JP4 on QSPI and switch the board off and on" -f ((Get-Date) - $start).TotalSeconds)
