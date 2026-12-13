# FANACOM

**FANACOM** (FPGA analog computer) is a digital analog computer for the
Digilent Arty Z7-20 (Zynq-7020). It is programmed like the classic machines:
you patch integrators, summers, potentiometers, multipliers, function
generators and comparators on a panel with the classic symbols, turn the
potentiometers, and watch the result on a scope, live, while it runs.

The FPGA design never changes. A pipelined engine works through a table of
elements at a fixed frame of 1 µs (2 µs for very large patches), so a new patch
or a turned potentiometer is a few register writes, with no FPGA compile.

## Status

Work in progress. Phases 1 to 3 are done:

| Phase | Content | State |
|---|---|---|
| 1 | Bit-exact C# model of the engine, measurements of number formats and integration method | done |
| 2 | Windows IDE: patch panel, rack view, potentiometers, IC/OP/HOLD/REP, scope, files, examples, offline simulator | done |
| 3 | RTL engine with its unit testbench: bit-exact with the model, 200 MHz on the Zynq-7020 | done |
| 4 | Board: block design, ARM program, protocol; the IDE connects | next |
| 5–7 | DAC and analog inputs, streaming, manual and release | planned |

## Contents

| Folder | Content |
|---|---|
| `design` | Design document (`design.md`), phase 1 report, symbol sheet |
| `engine` | The engine model (.NET 10): fixed point, element table, hardware image and scheduler; tests |
| `ide` | The IDE (WPF, .NET 10) and its panel library; tests |
| `fpga/rtl` | The engine in SystemVerilog |
| `fpga/sim` | Testbench and script: replays the model's vectors in the Vivado simulator |
| `fpga/syn` | Out-of-context build of the engine for timing and resources |
| `tools` | Measurement program (phase 1) and the vector generator for the testbench |

## Building

- Engine, IDE and tools: .NET 10 SDK, `dotnet build AnalogComputer.slnx -c Release`;
  tests with `dotnet test`.
- RTL: Vivado 2023.2. `fpga/sim/run_sim.ps1 -Vectors` generates the vectors
  and runs the bit-exact testbench (`-Vivado <installation folder>`, or set
  `XILINX_VIVADO`); `vivado -mode batch -source fpga/syn/engine_ooc.tcl`
  places and routes the engine alone and reports timing.

## Author

Dr. Andreas Eppinger
