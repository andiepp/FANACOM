# FANACOM

**FANACOM** (FPGA analog computer) is a digital analog computer for the
Digilent Arty Z7-20 (Zynq-7020), with the Trenz Electronic MAX1000 (Intel MAX 10)
as a low-cost entry board. It is programmed like the classic machines:
you patch integrators, summers, potentiometers, multipliers, function
generators and comparators on a panel with the classic symbols, turn the
potentiometers, and watch the result on a scope, live, while it runs.

The FPGA design never changes. A pipelined engine works through a table of
elements at a fixed frame of 1 µs (2 µs for very large patches), so a new patch
or a turned potentiometer is a few register writes, with no FPGA compile. On
the MAX1000 a serial engine computes a smaller machine (8 integrators, 16
summers) every 2, 5 or 10 µs, with the same numbers to the bit, and the
board's accelerometer brings its tilt into a patch.

<p align="center">
  <img src="docs/images/readme/hero.png" width="100%" alt="The FANACOM IDE: the Lorenz attractor on the patch panel and its butterfly on the scope; in front, the rack view of a damped mass-spring system">
</p>

<table>
  <tr>
    <td width="50%" align="center"><img src="docs/images/readme/tilt-rack.png" alt="The MAX1000 entry board: its accelerometer tilts a plane a ball rolls on"><br><sub>The MAX1000 entry board: its accelerometer tilts a plane a ball rolls on</sub></td>
    <td width="50%" align="center"><img src="docs/images/readme/equations.png" alt="The equations the patch computes, beside the running scope"><br><sub>The equations the patch computes, beside the running scope</sub></td>
  </tr>
  <tr>
    <td width="50%" align="center"><img src="docs/images/readme/bouncing-ball.png" alt="A bouncing ball: a comparator reverses the speed at the floor"><br><sub>A bouncing ball: a comparator reverses the speed at the floor</sub></td>
    <td width="50%" align="center"><img src="docs/images/readme/heat.png" alt="Heat conduction in a rod, by the method of lines"><br><sub>Heat conduction in a rod, by the method of lines</sub></td>
  </tr>
</table>

## Download

The [releases page](https://github.com/andiepp/FANACOM/releases) has:

- **FANACOM-IDE-…-win-x64.zip**: the IDE for Windows 10/11 (64 bit), one
  program file with everything it needs, and the manual. Unpack and start
  `FANACOM.exe`; it runs SIM, the bit-exact model of the machine, without any
  hardware.
- **FANACOM-Board-…zip**: the boot image for the Arty Z7-20's QSPI flash and the
  script that writes it (AMD Vitis 2023.2).
- **FANACOM-MAX1000-…zip**: the MAX1000's configuration (`.pof` for its flash,
  `.sof` for a JTAG load) for the Quartus Prime Programmer.
- **FANACOM-Manual-….pdf**: the manual ([docs/Manual.md](docs/Manual.md)).

## Status

All seven phases are done:

| Phase | Content | State |
|---|---|---|
| 1 | Bit-exact C# model of the engine, measurements of number formats and integration method | done |
| 2 | Windows IDE: patch panel, rack view, potentiometers, IC/OP/HOLD/REP, scope, files, examples, offline simulator | done |
| 3 | RTL engine with its unit testbench: bit-exact with the model, 200 MHz on the Zynq-7020 | done |
| 4 | Board: block design, ARM program, protocol; the IDE connects; examples bit-exact live on the board | done |
| 5 | Outside world: analog inputs A0..A8 (XADC), the scope channels as voltages on IO0..IO3, comparator pins IO4..IO7; Lorenz attractor on an oscilloscope | done |
| 6 | Continuous streaming to the IDE's scope (4 Mbaud USB serial); FANACOM boots from the board's flash and runs a stored startup patch without a PC | done |
| 7 | Manual (F1 in the IDE), help on every element (F2), release 1.0.0 | done |

Since then: a configurable rack (modules from a library), named potentiometer
parameters with units and ranges, the Arty's switches, buttons and RGB LEDs as
elements of the patch, the MAX1000 entry board with its serial engine
(release 1.3.0), and the MAX1000's accelerometer as the patch inputs AX, AY, AZ
(release 1.4.0).

## Contents

| Folder | Content |
|---|---|
| `design` | Design document (`design.md`), phase 1 report, symbol sheet |
| `docs` | The manual (`Manual.md`, built into `Manual.pdf`) and its pictures |
| `engine` | The engine model (.NET 10): fixed point, element table, hardware image and scheduler; tests |
| `ide` | The IDE (WPF, .NET 10) and its panel library; tests |
| `fpga/rtl` | The engine in SystemVerilog |
| `fpga/sim` | Testbench and script: replays the model's vectors in the Vivado simulator |
| `fpga/syn` | Out-of-context build of the engine for timing and resources |
| `fpga/board` | The Arty Z7-20 design (block design, constraints) and the ARM program with its build and JTAG scripts |
| `fpga/max1000` | The MAX1000 design: the serial protocol in logic, PLL, ADC, outputs; Quartus build and fit studies |
| `tools` | Test vectors for the RTL, measurements, `BoardCheck`, which compares the board with the model, and the manual and release builds |

## Building

- Engine, IDE and tools: .NET 10 SDK, `dotnet build AnalogComputer.slnx -c Release`;
  tests with `dotnet test`.
- RTL: Vivado 2023.2. `fpga/sim/run_sim.ps1 -Vectors` generates the vectors
  and runs the bit-exact testbench (`-Vivado <installation folder>`, or set
  `XILINX_VIVADO`); `vivado -mode batch -source fpga/syn/engine_ooc.tcl`
  places and routes the engine alone and reports timing.
- Board (Arty Z7-20): `vivado -mode batch -source fpga/board/build_hw.tcl`
  builds the bitstream, `xsct fpga/board/sw/build_sw.tcl` the ARM program
  (Vitis 2023.2), and `xsct fpga/board/sw/run.tcl` loads both over JTAG
  (jumper JP4 on JTAG). Then `dotnet run --project tools/BoardCheck -- <port> live`
  runs the examples on the board against the model, and the IDE's Machine menu
  connects to it. To boot from the board's flash: `fpga/board/sw/build_boot.ps1`
  makes BOOT.bin, `fpga/board/sw/program_flash.ps1` writes it (JP4 on JTAG),
  then JP4 on QSPI and a power cycle. Machine → Store this patch on the board
  keeps a patch in the flash that runs at power-up, without a PC.
- MAX1000: Quartus Prime Lite 18.1. `quartus_sh -t fpga/max1000/build_max1000.tcl`
  builds the `.sof` and `.pof`; `fpga/sim/run_sim.ps1 -Serial` checks the serial
  engine bit-exact and `fpga/sim/run_max1000_sim.ps1` the board's protocol
  (Vivado simulator). `BoardCheck` runs its checks on either board.
- Manual and release: `python tools/Build-Manual.py` builds `docs/Manual.pdf`
  (Python package `markdown`, Microsoft Edge); `tools/Make-Release.ps1` makes
  the release archives in `release/`.

## Author

Dr. Andreas Eppinger
