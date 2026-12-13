# Makes the release archives in release/ (design section 8, phase 7):
#   FANACOM-IDE-<version>-win-x64.zip   FANACOM.exe (self-contained, no .NET installation needed) and Manual.pdf
#   FANACOM-Board-<version>.zip         BOOT.bin for the QSPI flash, fsbl.elf,
#                                       program_flash.ps1, README.txt
#   FANACOM-Manual-<version>.pdf
#     .\tools\Make-Release.ps1
# Needs the board's boot image (fpga/board/sw/build_boot.ps1) and the manual (tools/Build-Manual.py).
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$proj = Join-Path $root 'ide\AnalogComputer.Ide\AnalogComputer.Ide.csproj'
$version = ([xml](Get-Content $proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$out = Join-Path $root 'release'
$manual = Join-Path $root 'docs\Manual.pdf'
$boot = Join-Path $root 'fpga\board\build\boot'
foreach ($f in $manual, (Join-Path $boot 'BOOT.bin'), (Join-Path $boot 'fsbl.elf')) {
    if (-not (Test-Path $f)) { throw "missing $f" }
}
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory $out | Out-Null

# the IDE: one self-contained exe (WPF cannot be trimmed), compressed
$pub = Join-Path $out 'ide'
dotnet publish $proj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $pub | Out-Host
if ($LASTEXITCODE) { throw 'publish failed' }
Copy-Item $manual $pub
$ideZip = Join-Path $out "FANACOM-IDE-$version-win-x64.zip"
Compress-Archive -Path (Join-Path $pub 'FANACOM.exe'), (Join-Path $pub 'Manual.pdf') -DestinationPath $ideZip

# the board
$brd = Join-Path $out 'board'
New-Item -ItemType Directory $brd | Out-Null
Copy-Item (Join-Path $boot 'BOOT.bin'), (Join-Path $boot 'fsbl.elf') $brd
Copy-Item (Join-Path $root 'fpga\board\sw\program_flash.ps1') $brd
$sha = (Get-FileHash (Join-Path $brd 'BOOT.bin') -Algorithm SHA256).Hash
@"
FANACOM $version, the board: Digilent Arty Z7-20

BOOT.bin holds the FPGA design and the ARM program (SHA-256 $sha).

Into the board's QSPI flash, once (with AMD Vitis 2023.2):
  1. JP4 to JTAG, connect the board's PROG/UART USB port.
  2. In PowerShell, in this folder:  .\program_flash.ps1
     (give -Vitis <Vitis folder>\bin if it does not find the tools; about 2 to 3 minutes)
  3. JP4 to QSPI, switch the board off and on.

LD0 lights when FANACOM runs (IC). Then connect the IDE: Machine -> Board on the board's serial port.
The manual (Manual.pdf, F1 in the IDE) has the details: section 9.
"@ | Set-Content (Join-Path $brd 'README.txt') -Encoding UTF8
$brdZip = Join-Path $out "FANACOM-Board-$version.zip"
Compress-Archive -Path (Join-Path $brd '*') -DestinationPath $brdZip

Copy-Item $manual (Join-Path $out "FANACOM-Manual-$version.pdf")
Get-ChildItem $out -File | ForEach-Object { "RELEASE: {0} ({1:N1} MB)" -f $_.Name, ($_.Length / 1MB) }
