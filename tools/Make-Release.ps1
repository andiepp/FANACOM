# Makes the release archives in release/ (design section 8, phase 7):
#   FANACOM-IDE-<version>-win-x64.zip   FANACOM.exe (self-contained, no .NET installation needed) and Manual.pdf
#   FANACOM-Board-<version>.zip         BOOT.bin for the QSPI flash, fsbl.elf,
#                                       program_flash.ps1, README.txt
#   FANACOM-MAX1000-<version>.zip       fanacom_max1000.pof for the configuration flash,
#                                       fanacom_max1000.sof for a JTAG load, README.txt
#   FANACOM-Manual-<version>.pdf
#     .\tools\Make-Release.ps1
# Needs the board's boot image (fpga/board/sw/build_boot.ps1), the MAX1000 build
# (quartus_sh -t fpga/max1000/build_max1000.tcl) and the manual (tools/Build-Manual.py).
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$proj = Join-Path $root 'ide\AnalogComputer.Ide\AnalogComputer.Ide.csproj'
$version = ([xml](Get-Content $proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$out = Join-Path $root 'release'
$manual = Join-Path $root 'docs\Manual.pdf'
$boot = Join-Path $root 'fpga\board\build\boot'
$max = Join-Path $root 'fpga\max1000\build\board\output_files'
foreach ($f in $manual, (Join-Path $boot 'BOOT.bin'), (Join-Path $boot 'fsbl.elf'), (Join-Path $max 'fanacom_max1000.pof'), (Join-Path $max 'fanacom_max1000.sof')) {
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

# the entry board: the MAX1000 (design 4.12)
$mx = Join-Path $out 'max1000'
New-Item -ItemType Directory $mx | Out-Null
Copy-Item (Join-Path $max 'fanacom_max1000.pof'), (Join-Path $max 'fanacom_max1000.sof') $mx
$pofSha = (Get-FileHash (Join-Path $mx 'fanacom_max1000.pof') -Algorithm SHA256).Hash
$sofSha = (Get-FileHash (Join-Path $mx 'fanacom_max1000.sof') -Algorithm SHA256).Hash
@"
FANACOM $version, the entry board: Trenz Electronic MAX1000 (Intel MAX 10, 10M08)

fanacom_max1000.pof  the configuration flash: FANACOM starts at every power-up (SHA-256 $pofSha)
fanacom_max1000.sof  a JTAG load into the FPGA only, until power-off or reset (SHA-256 $sofSha)

With the Intel Quartus Prime Programmer (Quartus Prime Lite, free of charge), the board on USB:
  1. Hardware Setup: the board's Arrow-USB-Blaster, mode JTAG.
  2. Add File: fanacom_max1000.pof, tick Program/Configure (CFM and UFM), Start.
     Writing the flash replaces whatever it held before.
  Or on the command line:
     quartus_pgm -c 1 -m JTAG -o "pv;fanacom_max1000.pof"
     quartus_pgm -c 1 -m JTAG -o "p;fanacom_max1000.sof"     (JTAG load only)

LED0 lights when FANACOM runs (IC). Then connect the IDE: Machine -> Board on the board's serial port;
the IDE recognises the MAX1000 and switches to its machine. This configuration (logic version 1.1)
reads the board's accelerometer into the patch elements AX, AY, AZ (IDE 1.4.0 or later). The button beside the eight LEDs is USER;
the one on the opposite side is the board's reset. The manual (Manual.pdf, F1 in the IDE): section 9.8.
"@ | Set-Content (Join-Path $mx 'README.txt') -Encoding UTF8
$mxZip = Join-Path $out "FANACOM-MAX1000-$version.zip"
Compress-Archive -Path (Join-Path $mx '*') -DestinationPath $mxZip

Copy-Item $manual (Join-Path $out "FANACOM-Manual-$version.pdf")
Get-ChildItem $out -File | ForEach-Object { "RELEASE: {0} ({1:N1} MB)" -f $_.Name, ($_.Length / 1MB) }
