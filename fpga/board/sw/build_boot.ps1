# Builds the boot image for the QSPI flash (design 4.11): FSBL, bitstream and ARM program in BOOT.bin.
#   .\fpga\board\sw\build_boot.ps1 [-Vitis <Vitis 2023.2 bin folder>]
# After build_hw.tcl and build_sw.tcl. Output: fpga/board/build/boot/BOOT.bin; program_flash.ps1 writes it.
param([string]$Vitis)
$ErrorActionPreference = 'Stop'
$build = Join-Path $PSScriptRoot '..\build' | Resolve-Path
if (-not $Vitis) {
    $Vitis = @($env:XILINX_VITIS) + (Get-PSDrive -PSProvider FileSystem | ForEach-Object { Join-Path $_.Root 'Xilinx\Vitis\2023.2' }) |
        Where-Object { $_ -and (Test-Path (Join-Path $_ 'bin\bootgen.bat')) } | ForEach-Object { Join-Path $_ 'bin' } | Select-Object -First 1
    if (-not $Vitis) { throw 'Vitis 2023.2 not found: give -Vitis <Vitis folder>\bin' }
}

# build_sw.tcl's platform builds the FSBL beside the ARM program
$fsbl = Join-Path $build 'sw\fanacom_pf\zynq_fsbl\fsbl.elf'
$bit = Join-Path $build 'hw\fanacom.bit'
$elf = Join-Path $build 'sw\fanacom_app\Release\fanacom_app.elf'
foreach ($f in $fsbl, $bit, $elf) {
    if (-not (Test-Path $f)) { throw "missing $f, build hw and sw first" }
}
$out = Join-Path $build 'boot'
New-Item -ItemType Directory -Force $out | Out-Null
$bif = Join-Path $out 'boot.bif'
$image = Join-Path $out 'BOOT.bin'
@"
the_ROM_image:
{
    [bootloader] $($fsbl -replace '\\', '/')
    $($bit -replace '\\', '/')
    $($elf -replace '\\', '/')
}
"@ | Set-Content -Encoding ascii $bif
& "$Vitis\bootgen.bat" -arch zynq -image $bif -o $image -w on
if ($LASTEXITCODE) { exit $LASTEXITCODE }
if (-not (Test-Path $image)) { throw 'bootgen wrote no BOOT.bin' }
Copy-Item $fsbl (Join-Path $out 'fsbl.elf') -Force
Write-Host ("BOOT: wrote {0} ({1:N0} bytes), SHA-256 {2}" -f $image, (Get-Item $image).Length, (Get-FileHash $image).Hash)
