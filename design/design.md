# FANACOM - design draft

Status: DRAFT 2026-12-12, not approved. Name FANACOM (FPGA analog computer), decision D0 of 2026-12-13.
Phase 1 done 2026-12-12; D2 and D6 decided by the user from the measurements
([phase1-report.md](phase1-report.md)).
Phase 2 (offline IDE) built 2026-12-12, approved by the user 2026-12-13; the
remaining items of section 6 (global time scale, scaling help, equations view)
and two editing functions (rotating symbols, moving cord segments) added the
same day (IDE 0.3.0). The retro look and the rack view (section 6.8) followed
on 2026-12-13 after the user approved the mockup (IDE 0.4.0).
Phase 3 (RTL engine) built 2026-12-13: bit-exact with the model, 200 MHz met
(section 4.8); confirmed by the user 2026-12-13, with D8 = per-patch frame.
Phase 4 (board) built 2026-12-13: all examples bit-exact live on the board (section 4.9); confirmed by the user 2026-12-13.
Phase 5 (outside world) built 2026-12-13: XADC inputs, sigma-delta outputs, comparator pins (section 4.10); confirmed by the user 2026-12-13.
Phase 6 (streaming, startup patch) built 2026-12-13: 4 Mbaud, the stream, FANACOM and a startup patch in the QSPI flash (section 4.11); confirmed by the user 2026-12-13.
Phase 7 (manual, help, release) built 2026-12-13: the manual `docs/Manual.md` with pictures rendered by the IDE itself, built into `docs/Manual.pdf` by `tools/Build-Manual.py` (Markdown to HTML, printed by Edge); F1 opens it (beside the program, else in `docs/`), F2 the element help, Help → How to patch the summary; IDE 1.0.0; `tools/Make-Release.ps1` makes the IDE as one self-contained program file (58.6 MB zip) with the manual, the board archive (BOOT.bin for the QSPI flash, fsbl.elf, program_flash.ps1, README.txt) and the manual as a PDF. The unpacked release passes the self-test; its BOOT.bin is the image the board boots from its flash. Booting from a microSD card (JP4 on SD) was tried with the only card at hand, 256 MB: the boot ROM stopped with error 0x200A before the FSBL ran (read over JTAG), and the card could not be reformatted; SD boot is therefore not offered (the user, 2026-12-13), only the QSPI flash.
Open decisions are listed in section 10. The classic analog-computer symbols
were chosen by the user on 2026-12-12 (section 3).

## 1. Goal

An analog computer in the programmable logic of the Zynq-7020 on the Digilent
Arty Z7-20, programmed the way the classic machines were: by patching
integrators, summers, coefficient potentiometers, multipliers and function
generators together on a patch panel, and turning the potentiometers while the
problem runs.

The patch panel is a Windows IDE. Three properties make it different from a
simulation program:

- **Live.** There is no compile step. A new wire, a new element or a turned
  potentiometer takes effect within one sample period (1 µs) while the problem
  runs, as on the real machines.
- **Real time.** The FPGA recomputes the whole circuit at a fixed rate of
  1 MHz. An integrator with time scale 1 integrates in real seconds; a curve on
  the oscilloscope is the computation itself, not a replay.
- **Classic.** Machine units (±1), inverting summers and integrators, input
  weights 1 and 10, potentiometers between 0 and 1, IC / OP / HOLD and
  repetitive operation, overload lamps. Scaling a problem into the machine is
  part of the work, as it was.

Inside, it is digital: fixed-point arithmetic, deterministic and repeatable to
the last bit. The same patch gives the same curve in the IDE's simulator and on
the board.

## 2. Principle: the patch is a table

The FPGA design never changes. It contains one pipelined arithmetic engine
that works through an **element table** once per sample period (a *frame*):

```
IDE  --patch, potentiometers, modes-->  ARM  --AXI-Lite-->  element table (BRAM, double-buffered)
                                                                   |
                       values (BRAM)  <-->  MAC lanes (DSP48, 200 MHz)  <-->  integrator states
                                                                   |
                                   capture -> IDE scope,  DAC -> oscilloscope,  XADC -> inputs
```

- Every element output is a **value slot** in block RAM.
- A table entry names the element's type, its output slot and its input
  terms. Each input term is a value slot and a coefficient (the potentiometer
  setting times the input weight 1 or 10).
- **Patching** writes table entries. The table is double-buffered: the IDE
  writes the shadow table, and the engine switches tables at a frame
  boundary, so a running problem never sees half a patch.
- **Turning a potentiometer** writes one coefficient word. It takes effect in
  the next frame.

The IDE translates the drawing into the table in microseconds. That
translation is the only processing between the panel and the machine.

The alternative, one hardware block per element wired through a crossbar, is
closer to a real machine but does not fit: a crossbar from 64 outputs to 128
inputs at 32 bits needs about 70,000 LUTs, more than the whole Zynq-7020 has.

## 3. Elements and symbols

![Classic analog-computer symbols](symbols.svg)

### 3.1 Conventions (as on the classic machines)

- **Machine unit:** every value lies between −1 and +1 machine unit (MU), the
  ±10 V of a real machine. Problems are scaled into this range.
- **Inverting:** summers and integrators invert, as their operational
  amplifiers did. A summer gives −(x1 + x2 + …); an inverter is a summer with
  one input.
- **Input weights** are 1 or 10 per input, chosen in the IDE; the number is
  written at the input, as in the symbol.
- **Coefficient potentiometers** set 0 ≤ a ≤ 1. Negative coefficients come
  from an inverter, as on the real machine.
- **Overload:** an element whose output exceeds ±1 MU lights its overload lamp
  (sticky until the next IC). Values are limited at ±1.25 MU, like an
  amplifier at its supply rails, so an overloaded patch shows the typical
  clipped curves instead of numbers wrapping around.

### 3.2 Element set (decision D2, decided 2026-12-12)

| Element | Count | Inputs | Function |
|---|---|---|---|
| Integrator | 16 | up to 4 weighted inputs, IC input | y = −(IC + k0 ∫ Σ wᵢ·aᵢ·xᵢ dt); time scale k0 = 1, 10, 100, 1000 |
| Summer / inverter | 32 | up to 4 weighted inputs | y = −Σ wᵢ·aᵢ·xᵢ |
| Coefficient potentiometer | 64 | 1 | y = a·x, 0 ≤ a ≤ 1 (folded into the next input's coefficient, see 4.2) |
| Multiplier | 8 | 2 | y = x1·x2 |
| Function generator | 4 | 1 | y = f(x) from a 1024-point table with linear interpolation (sin, abs, sqrt, dead zone, saturation, diode breakpoints, any curve) |
| Comparator + switch | 4 | a, b, control c (weighted sum) | y = a if c ≥ 0, else b |
| Reference | — | — | +1 and −1 MU |
| Analog input | 2..9 | — | XADC channels (shield A0..A5 and the differential pairs), in MU |
| Signal generator | 4 | — | y = A·wave(2π·f·t), sine, ramp or square, f = 0 … 50 kHz, A = 0 … 1; phase 0 in IC, stopped in HOLD (added 2026-12-12 at the user's request; not a classic element) |
| Analog output (DAC) | 2..4 | 1 | to an oscilloscope (D3) |
| Noise source | 1 | — | pseudo-random noise, ±1 MU (optional) |

That is about the size of a mid-range tabletop machine of the 1960s. The
counts are parameters of the RTL and can grow later without changing the
design.

## 4. The engine (FPGA)

### 4.1 Frame and real time

- Engine clock 200 MHz (Zynq FCLK), **frame = 200 clocks = 1 µs**, so the
  frame rate is exactly 1 MHz, independent of the patch size: a frame that
  needs fewer clocks waits for the next start. Time on the machine is
  therefore exact to the crystal (±50 ppm).
- **Capacity:** one MAC lane handles one input term per clock. Two lanes
  (value RAM read on both ports) give 400 input terms per frame. The full
  element set of 3.2 uses 264 terms with every input used (260 inputs and IC values, 4 DAC outputs), so it fits with 34 % margin.
  *Corrected by phase 3 (4.8):* the limit is the frame's clocks, not its
  terms. Each element starts on a pair of its own and a reader waits for its
  writer's result, so a frame needs 59 clocks for the smallest examples and
  about 250 for a random patch that uses the whole machine. Every example
  fits 1 µs; a patch that uses everything needs the 2 µs frame (see 4.8).
- Fallback if 200 MHz misses timing: 100 MHz and a 2 µs frame (500 kHz),
  with the same table.

### 4.2 Element table

Two memories, both double-buffered:

| Memory | Entry | Content |
|---|---|---|
| Element list | one per element, in evaluation order | type, output slot, first term, number of terms, parameter (time scale, function table, comparator mode) |
| Term list | one per input term | source value slot, coefficient |

A potentiometer costs no frame time: the IDE folds its setting into the
coefficient of every input it feeds (coefficient = a × weight). A potentiometer
whose output is probed or goes to the DAC gets a value slot of its own (a
one-term summer without inversion).

### 4.3 Evaluation order and integration

One frame:

1. Sources: references, XADC values, noise, integrator outputs (their state).
2. Algebraic elements (summers, multipliers, function generators, comparators)
   in **topological order**, which the IDE computes when it builds the table.
   Each reads the newest values, so a chain of summers settles within one frame.
3. Integrators update their state from their inputs.

**Algebraic loops** (feedback without an integrator, as used on real machines
for division and square roots with high-gain amplifiers) have no topological
order. The IDE marks them; a loop can be allowed with a one-frame delay in it,
which is a decision of the user per loop.

The **integration method** is decision D6, made by measurement with the C#
model (phase 1) before any RTL is written:

| Method | Frame cost | Note |
|---|---|---|
| Explicit Euler, all integrators at frame end | 1 pass | simplest; an undamped oscillator's amplitude grows slowly |
| **Semi-implicit** (integrators in order, later ones see new values) | 1 pass | stable amplitude for oscillators (symplectic Euler), order depends on the patch. **Chosen (D6)** |
| Heun / trapezoidal | 2 passes | second order, halves the frame rate or the capacity |

Accuracy goal: at least that of a good classic machine (components of 0.01 %,
about 0.1 % overall), for example an undamped 1 Hz oscillator whose amplitude
stays within 0.1 % over 100 s. Measured in phase 1 with the chosen method and
formats: +0.24 ppm over 100 s.

### 4.4 Number format

| Quantity | Format | Range, resolution |
|---|---|---|
| Value slot | 32-bit fixed point Q2.30 | ±2 MU (limited at ±1.25), 9.3·10⁻¹⁰ MU |
| Coefficient (potentiometer × weight) | 25 bits, Q5.20 | 0 … 10 (±16), 9.5·10⁻⁷ |
| Integrator state | 48 bits (the DSP48 accumulator), Q2.46 | 1 LSB = 1.4·10⁻¹⁴ MU; rounding drift at most 7·10⁻⁹ MU/s, independent of the time scale |
| Function table | 1025 points (1024 intervals), 32 bits each (Q2.30, as the values), linear interpolation with 21 fraction bits | phase 3 keeps the model's full width; four tables in two banks fill 16 block RAMs (18 Kb) |
| Generator phase | 48 bits per period, advanced by a step every OP frame (DDS) | frequency step 3.6·10⁻⁹ Hz; sine from a 1024-point table, interpolated with the next 22 phase bits |

A value × coefficient product needs two DSP48 slices (25 × 18 each); the
multiplier element (32 × 32) uses four, or one lane for two clocks. Formats are
part of D2 and are confirmed with the C# model.

### 4.5 Modes and control

- **IC:** integrators hold their initial condition (output = −IC).
- **OP:** compute.
- **HOLD:** integrators stop and keep their values; algebraic elements keep
  computing, so outputs can be read and potentiometers changed.
- **REP (repetitive operation):** a sequencer alternates IC for t_IC and OP for
  t_OP (each 1 µs … 100 s), so the oscilloscope shows a steady picture of a
  run that repeats 1 … 1000 times a second.
- **Single run:** IC, one OP period, HOLD.
- **Halt on overload** (option): switches to HOLD at the first overload.
- Time scale k0 per integrator, and a global factor on all of them, as on the
  machines' time-scale switches. The IDE folds the global factor into every
  integrator's k0 when it builds the table (product at most 1000), so the
  engine needs no register for it. Signal generators keep their frequency.

### 4.6 Readout

- **DVM:** any value slot can be read at any time (one AXI read).
- **Overload flags and peak values:** per element, sticky until IC. The peak
  value (largest |y| in the run) is the scaling help of the IDE (6.5).
- **Capture unit:** 4 channels, each any value slot, with a decimation factor;
  starts at the beginning of OP (in REP: every run) or on a comparator.
  Up to 8192 samples per channel in block RAM. A 3 s run decimated to 2048
  points per channel is 16 KB.
- **DAC outputs:** 2 to 4 channels, any value slot, updated every frame or at
  the DAC's rate.
- **Digital:** comparator outputs to shield pins, shield pins as switch inputs.

### 4.7 Resources (estimate)

| Part | LUTs | DSP48 | Block RAM (36 Kb) |
|---|---|---|---|
| Two MAC lanes, multiplier path, limiter | 2,000 | 8 | — |
| Tables (double-buffered), values, states | 1,000 | — | 6 |
| Function tables | 300 | — | 4 |
| Capture (4 × 8192 × 16 bit) | 500 | — | 16 |
| Sequencer, flags, peaks, AXI-Lite, DAC, XADC | 1,500 | — | 1 |
| **Total** | **about 5,300** | **8** | **27** |

The Zynq-7020 has 53,200 LUTs, 220 DSP48 slices and 140 block RAMs, so there
is room for more elements or a second engine. The estimate would also fit the
smaller Zynq-7010 of the Arty Z7-10 (17,600 LUTs, 60 block RAMs); supporting
it is not part of this draft.

*Measured in phase 3 (4.8):* the engine alone uses 5,458 LUTs (1,040 of them as
distributed RAM), 6,889 flip-flops, 20 DSP48 slices and 38 block RAMs (36 Kb),
capture, AXI and DAC not yet included. 32 of the block RAMs are the function
tables: four tables in two banks at 32 bits, held twice for the two points of
the interpolation. Interleaving even and odd points would halve that if room
is ever short.

### 4.8 The RTL engine (phase 3, 2026-12-13)

`fpga/rtl/ac_engine.sv` is one module with a write port (a 512-word queue)
and a read port. It computes exactly what the C# model computes: the
testbench compares every value, peak, overload flag, integrator state and
generator phase with the model after every frame.

**The pair stream.** The host (`HardwareImage` in the engine library) turns
the table into a stream of *pairs*: two terms, one per MAC lane, and an
information word (kind, unit, output slot, first, last). Each element starts
on a pair of its own, so the lanes never mix two elements. A term word holds
the coefficient (Q5.20), the source slot and a class: every mode, IC only (the
IC input of an integrator) or OP only (its other inputs). In HOLD the
integrators are skipped altogether.

**Pipeline.** Three clocks fetch a pair from block RAM. The head stage checks
whether a slot the pair reads is still being computed (a pending bit per
slot, looked up a clock ahead) and whether the writeback is free at the
element's latency (a reservation shift register). Then each lane reads its
value (distributed RAM, one copy per lane and one for the host), multiplies
(two DSP48 slices), rounds and accumulates. The element units follow:

| Kind | Result after the last pair | A reader can issue after |
|---|---|---|
| Summer, scale, comparator | 7 clocks | 11 clocks |
| Multiplier, function generator, integrator | 15 clocks | 19 clocks |
| Signal generator | 18 clocks | 22 clocks |

The writeback limits the value, sets the overload flag, writes the value
slot and clears its pending bit; three more clocks compare and write the
peak. Integrator and generator states belong to their unit (I1 is unit 0);
they change only in the frame's own writeback, so a reader in the same frame
gets the old output as the semi-implicit method (D6) demands.

**Ordering.** Any order of the table is correct as long as a reader of a new
value comes after its writer, and a reader of the old value (a feedback)
before it. Within these rules a list scheduler on the host
(`HardwareImage.Schedule`) fills the waits with independent elements, by
critical path. The results are the same bit for bit; the frames get shorter
(Lorenz 102 → 80 clocks, the whole machine 426 → 249). The host's estimate of
a frame's clocks matches the RTL within 2 clocks, so the IDE can check a
patch against the frame before it is loaded.

**Control.** Host writes are applied only between frames; a frame starts
when the queue is empty. Two table banks: the host writes the idle one and
switches with one write. The sequencer (IC, OP, HOLD, REP, single run) is the
model's `NextMode`. A period register starts a frame every N clocks (0: a
frame for each Step write, as the testbench does); a frame still running at
the next start counts as *late*.

**Register map** (word addresses; values 64 bits wide):

| Write | Address | Read | Address |
|---|---|---|---|
| value slot (inputs, references) | 0x0000 + slot | value slot | 0x0000 + slot |
| mode: 0 IC, 1 OP, 2 HOLD | 0x0100 | peak | 0x0100 + slot |
| IC frames, OP frames | 0x0101, 0x0102 | overload flags, 32 per word | 0x0200 + word |
| start: 1 REP, 2 single run | 0x0103 | status: mode, any overload, bank, idle | 0x0300 |
| period (clocks per frame, 0 = step) | 0x0104 | frames, run frames | 0x0301, 0x0302 |
| step (frames to compute) | 0x0105 | clocks of the last and the longest frame | 0x0303, 0x0304 |
| bank to switch to | 0x0106 | late frames | 0x0305 |
| clear states (bits 0–15 integrators, 16–19 generators) | 0x0107 | integrator state, Q2.46 | 0x0310 + unit |
| pair count of bank 0, 1 | 0x0108, 0x0109 | generator phase | 0x0320 + unit |
| integrator gain k0·h·2^50 | 0x0200 + bank·16 + unit | | |
| generator step, amplitude, waveform | 0x0240 + bank·16 + unit·4 + 0..2 | | |
| term words, information words | 0x1000, 0x1400, 0x1800 + bank·0x200 + pair | | |
| function points (1025 per table) | 0x4000 + bank·0x2000 + table·0x800 + point | | |

**Verification.** `tools/RtlVectors` runs the model on the eleven examples
and three random patches (gentle, with overloads, the whole machine: 74
elements, 267 terms) through IC, OP, changed coefficients, HOLD with new
inputs, REP, a single run and a bank switch, 2,350 frames each, and writes
every write and every expected result. `fpga/sim/run_sim.ps1` replays them
in the Vivado simulator: **all 14 cases bit-exact, 32,900 frames, 0
mismatches**, plus a check of the frame clock (timed frames, late count).

| Example | Clocks per frame | | Example | Clocks per frame |
|---|---|---|---|---|
| Harmonic oscillator | 59 | | Rössler attractor | 68 |
| Damped mass-spring | 59 | | Predator and prey | 59 |
| Pendulum | 78 | | Bouncing ball | 71 |
| Van der Pol | 97 | | Heat conduction | 70 |
| Duffing | 97 | | Low-pass filter | 62 |
| Lorenz attractor | 79 | | Random patches | 146, 151, 247 |

**Timing.** Placed and routed alone (out of context) on the XC7Z020-1 with a
5 ns clock: **200 MHz met**, worst setup slack +0.075 ns, hold +0.053 ns,
no failing endpoint. The first build missed by 3.1 ns; the fixes were extra
pipeline stages where they cost nothing at the frame's start or end: the
peak's read, compare and write over three clocks, the frame start registered
(one clock later), host writes decoded a clock ahead, counters without wide
compares, the multiplier's limit split into compare and select, and the
pending bits looked up a clock ahead. They add about 7 clocks to every frame,
which the clock estimate includes. The routed netlist runs the same
testbench bit-exact (`run_sim.ps1 -Netlist`). The fallback of 100 MHz is not
needed. Inside the full design (AXI, capture, DAC) the margin is small, so
the phase 4 build may need one of the same fixes again.

**Capacity, corrected.** The 400 terms of 4.1 assumed that the lanes are
never idle. They are, while a reader waits for its writer: the frame's
clocks follow the longest chain of dependent elements, plus about 10 clocks
of start, fetch and writeback. All examples need less than half of the 200
clocks. A patch that uses the whole machine needs about 250, so it runs with
the 2 µs frame. Since the step h is folded into every integrator's gain and
every generator's phase step, the IDE can choose the frame per patch (1 µs
when the estimate fits, 2 µs otherwise) without any change to the engine;
this is decision D8, decided 2026-12-13 for the per-patch frame.

*Built the same day (IDE 0.5.0):* `Translator.BuildForMachine` builds the table
for 1 µs and keeps it when `HardwareImage.FrameClocks` fits 200 clocks, else
builds it for 2 µs (400 clocks); a patch that needs more is refused. The old
check of 400 terms is gone. The model engine takes a table with the other
frame at the next frame boundary, the simulator paces and sweeps at the
table's frame rate (REP and single run restart with the new frame counts), and
the status bar shows the frame and the clocks, for example *1 µs frame · 59 of
200 clocks*. `HardwareImage.PeriodClocks` gives the Period register's value
for phase 4. The signal generators keep their 50 kHz limit; on the 2 µs frame
that is 10 frames per period.

### 4.9 The board (phase 4, 2026-12-13)

**Block design** (`fpga/board/build_hw.tcl`): the Zynq PS with the board
preset, and the engine as one AXI4-Lite slave (`fpga/rtl/fanacom_top.v`) at
0x43C00000 on M_AXI_GP0. The PS side of the bus runs at 100 MHz (FCLK0), the
engine at 200 MHz (FCLK1); the AXI interconnect between them has a clock
converter, so the engine sees one clock. The four green LEDs are the lamps:
LD0 IC, LD1 OP, LD2 HOLD, LD3 overload. The engine stays a self-contained AXI
block, so phase 8 can put it beside other PS software (decision D1).

**AXI-Lite wrapper.** An engine register at word address *a* is at byte
address 8·*a*: the low word at +0, the high word at +4. Writing the high word
sends both words to the engine's queue (the response waits while the queue is
full); reading the low word reads the engine and keeps the high word for a
read at +4. From 0x80000: identification "FANA", wrapper version, engine
clock in Hz, and a register that resets the engine. The AXI side resets only
with the system reset, so a reset of the engine never loses a transfer.

**Capture unit** (4.6, as built). Four channels, each any value slot, 4096
samples of 32 bits each (the full Q2.30 value, so the comparison with SIM is
bit for bit; 16 block RAMs as the estimate). After every OP frame it reads
the four slots from its own copy of the value slots in four clocks and
decides in a fifth; the host queue waits meanwhile. Modes: start at the next
run start (REP: every run; also a manual OP from IC), at the next OP frame,
or when channel A rises through zero (a comparator output on A triggers on its
edge), with a timeout after which it starts anyway (the scope's AUTO). Then
one sample every *decimation* OP frames until *length* samples are in.
`CaptureModel` in the engine library is the same unit in C#, bit for bit.

| Write | Address | Read | Address |
|---|---|---|---|
| capture slots, A in bits 7..0 … D in 31..24 | 0x010A | capture: samples taken, state, timeout flag | 0x0306 |
| decimation (OP frames per sample) | 0x010B | run frames at the first sample | 0x0307 |
| length (1 … 4096) | 0x010C | samples | 0x8000 + channel·0x1000 + sample |
| arm: 0 off, 1 run start, 2 next frame, 3 channel A | 0x010D | | |
| timeout for mode 3 (0: wait) | 0x010E | | |

**Verification.** `tools/RtlVectors` arms the capture in every phase of its
script (run start in IC, channel A with an input that rises through zero,
the timeout, REP across runs, the next frame, a long record), and the
testbench checks state, count, trigger frame, timeout flag and every sample:
all 14 cases bit-exact at full length. With `run_sim.ps1 -Axi` the same
testbench goes through the AXI wrapper, transfer by transfer as the PS makes
them: all 14 cases bit-exact.

**Build.** The whole design (PS, interconnect, wrapper, engine with capture)
uses 6,736 LUTs (1,419 as memory), 9,487 flip-flops, 20 DSP48 and 54 block
RAM tiles of the XC7Z020. The first build missed 200 MHz by 4 ns: the
capture's decision did its wide compares (timeout, decimation, count) in the
clock that decides. It now works them out while the four channels are read,
and the decision clock only selects. With that, **200 MHz is met in the full
design, worst setup slack +0.002 ns, hold +0.025 ns** (after the post-route
optimisation). The margin is zero: any change to the engine can tip it, and
then the next step is one of the fixes of 4.8 again, or a lower engine clock
(150 MHz from an MMCM: 150 clocks per 1 µs frame, all examples still fit).

**On the board** (2026-12-13, loaded over JTAG with `fpga/board/sw/run.tcl`).
`tools/BoardCheck <port> live` runs every example as a single run on the
engine's own frame clock, 2,010,000 frames (2.01 s) each, and compares the
capture of its four scope channels (4,000 samples each) and the integrator
states with the model: **all 11 examples bit-exact, no late frame**; the
phase's "done when". `BoardCheck <port> vectors` replays the RTL vectors over
the serial port, every frame stepped and compared: **all 14 cases bit-exact**
(the RTL testbench's cases, with their 5 captures each). `BoardCheck <port> machine`
drives the IDE's Board machine: a REP sweep equals the model's run sample for
sample, real time (speed 1.000), manual OP sweeps, a turned potentiometer, and
a patch on the 2 µs frame (500 k frames a second): all pass.

**IDE 0.6.0.** The Machine menu switches between SIM and the board on a
serial port. Both machines get every change, so SIM is ready when the board
goes. The board's display is one read-ranges command every 50 ms (status,
values, peaks, overload words, the capture's new samples); its scope sweeps
are the capture unit's, armed for each sweep with the scope's channels, time
base and trigger (run start in REP and single runs, channel A or AUTO in
manual OP). Halt on overload acts within one poll on the board, at the frame
in SIM.

**Updates while the engine runs** (found by the user 2026-12-13: a turned
potentiometer did not change the scope). The ARM writes word by word, and the
engine starts frames whenever its queue is empty, so a frame of the old table
could run between the new initial values and the bank switch and leave a stale
value in a reference slot. The Board machine now frames every update with
period 0 (no frame starts) and the period again, so it lands between two frames
as a whole, as in SIM; machine time counts frames, so the pause of a few µs does
not show. (Second fault in the same place: the coefficient update compared the
new table with itself and wrote nothing.) `BoardCheck <port> machine` turns a
potentiometer in REP and compares the next sweep with the model's run.

### 4.10 The outside world (phase 5, 2026-12-13)

Decision D3 for now: **first-order sigma-delta outputs on shield pins**, with an
RC low-pass at each pin; nothing to buy. A Pmod DAC can be added beside them
later. Everything sits in the wrapper (`fanacom_top.v`, `fanacom_xadc.v`); the
engine only gives out what it already has. The wrapper answers engine
addresses 0xF000..0xF0FF itself, so the ARM program and the protocol are
unchanged (wrapper version 2.0):

| Address | Write | Read |
|---|---|---|
| 0xF000 + n | input An (n = 0..8): [7:0] value slot, [8] on, [31:16] zero code | [15:0] last result, [31:16] results so far |
| 0xF010 + k | pin k (IO4..IO7): [7:0] a comparator's output slot, [8] on | as written, [16] the pin |
| 0xF020 + c | | output c (IO0..IO3): [15:0] code |

**Analog inputs A0..A8** (the IDE's analog input elements). The XADC scans the
nine auxiliary inputs the board brings out in a continuous sequence (25 MHz
ADC clock, extended settling; with the calibration ten conversions a round,
measured 62 kS/s per input): A0..A5 at the shield's
A0..A5 (0..3.3 V at the pin, through the board's divider), A6..A8 at the pairs
A6/A7, A8/A9, A10/A11 (0..1 V between the two pins). Every result goes into the
input's value slot through the engine's write queue, so it lands between two
frames like a host write: Q2.30 = clamp(result − zero code, ±40960) · 2^15.
With the zero code 0x8000 the whole range is ±1 MU: **A0..A5: 1.65 V at the pin
= 0 MU, 0 V = −1 MU, 3.3 V = +1 MU.** On the board the analog inputs' knobs
(their value in SIM) are not used.

**Outputs A..D on IO0..IO3** follow the scope's channels A..D (the capture's
channel slots): the engine reads the four channels after every frame now, in
every mode (the capture still decides only after OP frames, as before). Code =
value × 0.80078 (shift-adds) + 32768, so **±1.25 MU spans 0..3.3 V: 0 MU =
1.65 V, ±1 MU = 1.65 V ± 1.32 V.** A first-order sigma-delta at 25 MHz makes
the pin's duty cycle the code. A scope channel that is off points at slot 255, which
the IDE keeps at 0, so its output stays at 1.65 V (found by the user: with no
channel set, all outputs showed slot 0). At the pin: 1 kΩ and 10 nF to ground (16 kHz),
better a second stage of 10 kΩ and 1 nF; the oscilloscope at the capacitor.

**Comparator pins IO4..IO7** show comparators C1..C4: high when the
comparator's control was ≥ 0 in its last frame.

**Checks.** The AXI testbench (`run_sim.ps1 -Axi`) has the XADC replaced by a
stand-in with fixed results and checks, after all vectors: an input in its
slot, the clamp, the DAC codes from the slots' values, the sigma-delta duty
(ones in 65,536 updates = the code ±1) and a comparator pin against the
engine's decision. `BoardCheck <port> io` does what can be done with nothing
wired: every input converts at its rate, its slot holds its result, the DAC
codes of +1 and −1 are exact, and IO4 follows a comparator switching on a sine.
The "done when" of phase 5 needs the oscilloscope: the Lorenz attractor in XY
from outputs A and B, and a real signal from a generator at A0 through a
patched low-pass filter.

**Results** (2026-12-13). Both testbenches pass (plain at scale 0.2, AXI with
the outside world at 0.05). The full design meets 200 MHz again: setup slack
+0.008 ns, hold +0.018 ns; 7,736 LUTs, 10,695 flip-flops, 20 DSP48, 54 block
RAM tiles. On the board: `BoardCheck io` all pass (nine inputs at 62 kS/s each,
open inputs at 0.005..0.015 V, that is about −1 MU; codes of ±1 exact; IO4 high
in 151 of 300 reads of a comparator on a sine), and `live` (11 examples
bit-exact) and `machine` pass as in phase 4.

**On the oscilloscope** (the user, 2026-12-13): the Lorenz attractor in XY from
outputs A and B through the RC filters, and a generator's sine at A0 through a
patched low-pass filter: the output on IO1 smaller than the input on IO0 and
lagging behind it. Phase 5 done.

### 4.11 Streaming and the startup patch (phase 6, 2026-12-13)

Decisions (the user, 2026-12-13): **the stream goes over the USB serial port**,
made faster (D4: no Ethernet); **FANACOM boots from the QSPI flash** in place
of what the flash held before, with a startup patch beside it.

**Faster serial.** 4,000,000 baud: exact on both sides (the PS UART's 100 MHz
/ 25, the FTDI's 12 MHz / 3), 400 KB/s. Firmware 1.1 sets it; the IDE tries
4 Mbaud first and 921,600 for firmware 1.0.

**The stream.** The capture unit takes up to 4,096 samples per sweep and the
PC arms it again for the next one, so in manual OP there is a gap between two
sweeps. The stream has none: the wrapper takes the four channels after every
*decimation*-th OP frame (the same values the DAC outputs get), 16 bits each
(the value >> 16: 1 MU = 16,384, ±2 MU), into a FIFO of 2,048 samples; the ARM
moves them into a ring of 1 M samples in DDR whenever it waits (also while it
sends an answer), and the IDE fetches them with its display poll. At 40 kS/s
(320 KB/s) the four channels fill most of the link. The IDE streams in manual
OP whenever the sweep needs no more than that (2,000 points a sweep: sweeps of
50 ms or longer on the 1 µs frame) and builds the sweeps on the PC as SIM
does: the first from the run's start, then channel A rising through zero, or
free running; shorter sweeps and REP stay with the capture unit.

| Address | Write | Read |
|---|---|---|
| 0xF030 | decimation (OP frames per sample, 0: off); empties the FIFO, the next OP frame is sampled | [12:0] samples in the FIFO, [31:16] samples lost (FIFO full) |
| 0xF031 | | the oldest sample: low word A [15:0], B [31:16]; high word C, D (reading the low word takes it out) |

Protocol (firmware 1.1): 0x08 stream (up to *n* samples from the ring → lost
in the FIFO, lost in the ring, count, samples of 8 bytes), 0x09 stream start
(decimation; empties the FIFO and the ring).

**The startup patch.** The flash holds the boot image (FSBL, bitstream, ARM
program) from offset 0 and, at 0xF00000, a startup patch: a header ("FPAT",
version, length, CRC-32) and the engine writes the IDE would send for the
patch and its run mode (table, initial values, inputs and pins, the outputs'
channels, REP times and the start). At power-up the ARM program runs them, so
the board computes the patch without a PC; the IDE can connect at any time
(it resets the engine and takes over) and can store a new patch or clear it
(Machine menu). Protocol: 0x0A startup patch (begin, data, commit: erase,
program and verify; clear; info; run it now).

**Build and boot.** `fpga/board/sw/build_boot.ps1` puts the FSBL, the
bitstream and the ARM program into BOOT.bin (4.2 MB); `program_flash.ps1`
writes and verifies it over JTAG (JP4 on JTAG, about 2.5 minutes); then JP4 on
QSPI and the board boots FANACOM by itself. A JTAG load (`run.tcl`) still
works with JP4 on JTAG.

**Results** (2026-12-13). The first build missed 200 MHz by 0.38 ns: the
bus read decode (now one clock later, from a registered address) and the
stream's 32-bit decimation counter (its zero test and reload worked out a
clock ahead). Then: setup slack +0.064 ns, hold +0.014 ns; 7,910 LUTs, 11,005
flip-flops. Both testbenches pass (the AXI one with a stream check: frames 1,
4, 7, 10 at decimation 3, nothing when off). On the board (JTAG load):
`BoardCheck stream` runs the Lorenz attractor, the harmonic oscillator and
the low-pass filter for 3 s each at 40 kS/s: about 127,000 samples each,
330 KB/s, **none lost, every sample equal to the model**; `BoardCheck patch`
stores a startup patch (0.3 s, read back), runs it after an engine reset as
at power-up (REP, output A moving) and clears it; `machine` (now with the first
stream sweep of a manual OP against the model: 2,000 samples, 0 differ, and
real time from the frame counter: 1.00 M and 0.50 M frames a second), `io` and
`live` (11 examples bit-exact) pass. IDE 0.8.0. BOOT.bin written into the
flash and verified (SHA-256 0D228B87...). The user (2026-12-13): the board boots FANACOM from the flash, and continuous OP works on the IDE scope; a stored startup patch runs on the oscilloscope after a power cycle with no IDE running. Phase 6 done.
### 4.12 The entry board: MAX1000 and the serial engine (D9)

**Why a second engine.** The MAX1000 (Trenz Electronic TEI0001, Intel MAX 10
10M08) has 8,064 logic elements (one 4-input LUT and one flip-flop each),
42 RAM blocks of 9 Kbit (378 Kbit) and 24 multipliers of 18 × 18 bits. The
fit study (`fpga/max1000/fit_study.tcl`, Quartus Prime Lite 18.1) synthesised
the Arty's engine with every memory cut to a small machine's size (capture
512 samples, function tables 2,048 points, 256 term pairs): 17,682 logic
elements, 8,232 registers, 303 Kbit and 65 multipliers of 9 bits (the 10M08
has 48), before the host protocol that the Arty's ARM does. That is 2.2 times
the device, and one MAC lane less does not close it. **Decided by the user
2026-12-13: a serial engine** for the MAX 10, with the same formats, so SIM
stays bit-exact for it as for the Arty.

**The serial engine** (`fpga/rtl/ac_serial.sv`) works through the element
list in its order, one element after the other, with one arithmetic unit:

- **One multiplier,** a signed 46 × 34-bit product every clock (pipelined,
  six 18 × 18 multipliers), used for everything the model multiplies: term
  = value × coefficient (32 × 25), the multiplier element (32 × 32), the
  interpolation of a function or the sine ((y1 − y0) × fraction), the
  generator's amplitude (wave × coefficient), and the integrator's gain in
  two passes (Σ × upper and lower 22 bits of the 44-bit gain, summed exactly
  in a wide accumulator, so (Σ·G + ½) >> 34 is the model's to the bit).
- **No pending bits, no scheduler:** an element starts when the one before
  it has written its result, so the order of the table is the model's order
  and the semi-implicit method (D6) holds by itself. The generator's phase
  advances in its own element's turn, which gives the model's result because
  nothing else reads it.
- **Cost per element** (built, the same clocks in IC, OP and HOLD): one
  clock per term plus 10 for a summer, scale or comparator, 16 for a
  multiplier, 19 for a function generator, 20 for an integrator, and 22 for
  a signal generator (no terms); a frame adds 14 (start, the last result's
  writeback, the capture's reads after it). The host computes the frame's
  clocks exactly (`SerialImage.FrameClocks`), and the testbench checks
  every frame against it.
- **Clock and frame:** 100 MHz from the board's 12 MHz oscillator (PLL), so
  a frame of 2, 5 or 10 µs has 200, 500 or 1,000 clocks. The IDE picks the
  shortest frame the patch fits, as D8 does with 1 and 2 µs on the Arty; h is
  folded into the gains and phase steps as before. Every example fits 2 µs
  (68 to 161 clocks); a random patch of the whole small machine needs
  649, so 10 µs. A signal generator is limited to
  a tenth of the frame rate (10 kHz at 10 µs, 50 kHz at 2 µs).
- **Machine (the board's profile):**

  | Element | Arty Z7-20 | MAX1000 |
  |---|---|---|
  | Integrators | 16 | 8 |
  | Summers | 32 | 16 |
  | Potentiometers | 64 | 32 |
  | Multipliers | 8 | 2 |
  | Function generators | 4 | 2 |
  | Comparators | 4 | 2 |
  | Signal generators | 4 | 2 |
  | Analog inputs | 9 | 8 (A0 … A7, the header's AIN pins, 0 … 3.3 V = −1 … +1) |
  | Scope outputs / comparator pins | 4 / 4 | 4 / 2 (sigma-delta on header pins, RC as on the Arty) |
  | Capture per channel | 4,096 | 1,024 |
  | Board's own | SW0, SW1, BTN0 … 3, LD4, LD5 | 8 LEDs LED0 … LED7 (brightness 0 … 1 MU), button USER |

- **Memory** (RAM blocks of 9 Kbit): element and term lists in two banks 3,
  value slots 1 (128 slots), peaks 1, states, gains and generator settings 2
  (48 bits wide), function tables 8 (two tables of 1,025 points, one bank: a
  new function is written while the machine is in IC), sine 4, capture 16:
  **34 of 42** (measured). The 1,025th point of a table sits in a register,
  so 1,024 points fill whole blocks; each table and the sine are split into
  even and odd points, so an interval's two points come from two blocks at
  once. The RAM read ports are the engine's during a frame: the host reads
  values, peaks and states between frames (a read waits at most one frame).
  The sine's contents come with the configuration only in the MAX 10's mode
  with memory initialisation (`SINGLE IMAGE WITH ERAM`).
- **Measured (stage 2):** the engine with its capture, placed alone on the
  10M08 at 100 MHz (`fpga/max1000/engine_fit.tcl`): **5,491 of 8,064 logic
  elements** (68 %), 3,375 registers, 34 of 42 RAM blocks, 12 of 48
  multipliers of 9 bits, Fmax 105 MHz at the slow corner. The estimate was
  3,000; with the protocol, ADC, outputs and LEDs (about 1,300) the board
  comes to some 85 %: tight but inside, and stage 3 can narrow counters
  that need not be 32 bits.
- **Measured (stage 3):** the whole board (`fpga/max1000/build_max1000.tcl`):
  **7,661 of 8,064 logic elements** (95 %), 4,808 registers, 39 of 42 RAM
  blocks, 12 of 48 multipliers, 100 MHz met at every corner (setup slack
  +0.39 ns at 85 °C, with the fitter's high-performance effort and physical
  synthesis). The top level came to some 2,200 logic elements, not 1,300; to
  get there everything outside the engine runs one item a clock: the four
  DAC channels share one shift-add chain (the Arty's formula, bit for bit,
  25 MHz each), the eight LEDs one 8-bit sigma-delta (12.5 MHz each), the
  analog inputs' maps and results sit in two RAM blocks, and the 50 ms
  timeout and the button's debounce count the 1.3 ms tick, not clocks. The
  PLL gives the ADC 80 MHz (it divides to 1 MHz itself) and the engine
  100 MHz, so its VCO runs at 1,200 MHz and it locks from 6 to 13 MHz (with
  10 MHz for the ADC the VCO would sit at its lowest, and the lock range
  would start at the crystal's 12.0 MHz). First load over JTAG: hello,
  writes and reads, frames at the set period, all eight inputs converting,
  blocks of 120 words out and back, the engine reset.

**No processor.** The MAX1000 has no ARM, so the board's top level
(`fpga/max1000/fanacom_max1000.sv`) does the Arty firmware's serial protocol
in logic: the same frames (0xA5, command, length, payload, CRC-16), hello,
write list, read ranges, capture read, at 4 Mbaud on the board's USB serial
port (100 MHz / 25). A host write waits at most one frame (writes come over
the serial line far slower than frames), so a one-word holding register
replaces the Arty's 512-word queue; the IDE's framing of an update by period
0 … period N works unchanged. The register map is the Arty's where the
meaning is the same (values, peaks, flags, status, counters, capture, mode,
REP, period); the table words differ (element and term lists instead of
pairs). The hello carries the board's profile (an engine kind and the
counts above), and the IDE follows it: palette, rack, frames, the board's
own elements. The stream and a startup patch in the MAX 10's user flash
follow later, if the first build leaves room (the first build leaves 400
logic elements and 3 RAM blocks: they answer "unknown command" for now).

**The board's top level** answers hello with the Arty's 20 bytes and one
more, the board's profile (1 = MAX1000); its wrapper version is 1.0 and its
"firmware" (the protocol logic) 1.0, so the IDE neither streams nor stores a
startup patch on it. A request waits in a buffer of 2,048 bytes and runs when
its CRC is right; an answer is at most 2,048 bytes too (the hello says so, and
the IDE splits its reads and writes to it). The outside world has the Arty's
registers where they mean the same: inputs at 0xF000 + n (A0 … A7, the ADC's
12 bits scaled to 16, 1.65 V = 0 MU), comparator pins at 0xF010 + k (header
D12, D13), DAC codes at 0xF020 + c (sigma-delta on D8 … D11), the button
USER at 0xF040, LED0 … LED7 at 0xF050 + j (an 8-bit code, read twice in
[31:16], so full brightness reads 0xFFFF as on the Arty). While no slot is
mapped to them, LED0 … LED3 show IC, OP, HOLD and an overload. The protocol
testbench (`fpga/sim/tb_max1000.sv`, with models of the PLL and ADC) checks
every command, the error answers, the restart after a pause, the reset, and
the outside world's registers.

**Code that Quartus 18.1 reads:** no size or type casts (the fit study found
that Quartus 18.1 rejects both), RAMs and multipliers inferred from plain
code, so the same RTL also runs in the Vivado simulator; the MAX 10's ADC is
an Intel block in the top level only, with a model for simulation as the
XADC has.

**Stages:**

1. *Model and host:* board profiles (`Capacity` per board), the serial image
   (element and term lists, register map, exact clock count), frames of 2, 5
   and 10 µs; SIM can run as either board (Machine menu). Unit tests.
2. *The serial engine* in RTL and its testbench: the eleven examples and
   random patches sized for the small machine, every value, peak, flag,
   state and phase after every frame, bit-exact against the model.
3. *The board:* PLL, protocol, capture, outputs, ADC, LEDs and button;
   Quartus build, fit and timing at 100 MHz (fallback 75 MHz and longer
   frames). Loaded over JTAG first (SRAM, the flash keeps what it holds).
4. *IDE and checks:* Machine → Board finds a MAX1000 by its hello, the
   profile sets palette and rack (field "MAX1000": LED0 … LED7, USER),
   BoardCheck runs its checks on either board; manual. Writing the
   configuration flash only after asking.

**Measured (stage 4),** on the board over JTAG (SRAM): BoardCheck `vectors`
replays the serial vectors (14 files, 32,900 stepped frames, every value,
peak, flag, state, capture and the clocks of every frame) with 0 mismatches
in 27 minutes (the USB serial's latency: some 50 ms a frame); `live` runs the
eleven examples that fit (all at 2 µs, 60 to 153 clocks) in real time, capture
and states bit-exact; `machine` drives the IDE's Board machine (outputs, REP
sweeps against the model, a turned potentiometer, manual OP, a 5 µs patch at
200 k frames a second); `io` finds 30.1 kS/s on every input and the DAC codes
exact; `keys` the LED codes (FFFF full, 8080 half) and the button USER. The
IDE takes the board's profile on connecting; the MAX1000's LEDs are a new
element kind (Lamp, "LED0" … "LED7", one input), its button is BTN0 (shown as
USER). The reset button beside it is nCONFIG: it reloads the flash.
## 5. ARM program and protocol

Bare metal on Cortex-A9 core 0:

- carries the IDE's commands from the USB serial port to the engine's AXI-Lite
  registers: write shadow table, switch tables, write coefficient, mode and
  REP times, read values, flags, peaks, capture data, board identification;
- framed binary messages with a checksum; every command is answered;
  as built (firmware 1.0, 921,600 baud): 0xA5, command, length (2), payload,
  CRC-16/CCITT-FALSE (2); the answer has the command with bit 7 set and a
  status byte first. Commands: 0x01 hello, 0x02 write (address, 64-bit data),
  0x03 read (64 bits), 0x04 read block (low words of consecutive addresses),
  0x05 reset the engine, 0x06 write block (consecutive addresses, 32-bit data),
  0x07 read ranges (several blocks in one answer: the IDE's display poll);
  BoardLink in the engine library is the PC side;
- since phase 6 (4.11): firmware 1.1 at 4,000,000 baud, the stream (0x08, 0x09)
  and the startup patch in the QSPI flash (0x0A), run at power-up.

**Bandwidth.** Patch and potentiometer commands are small (a turned knob is
one word). The scope needs more: in REP, one capture per run (16 KB) fits the
serial port at 921,600 baud about five times a second; continuous OP with four
channels at 50 kS/s needs about 3.2 Mbit/s. Decision D4.

## 6. The IDE

Windows, WPF on .NET 10 (D5), no installation needed, with an offline mode.

### 6.1 Patch panel

- A grid with the classic symbols of section 3. Every element has the number
  of its place in the machine (I1 … I16, S1 … S32, P1 … P64, M1 … M8, F1 … F4,
  C1 … C4), as on a real patch field.
- The palette shows what is left (*Integrator 14 of 16 free*), because the
  machine is finite, as the real ones were.
- Wires are drawn from an output to an input and routed at right angles. Any
  segment of a wire can be dragged sideways; the corners follow and are saved
  with the patch ("Automatic route" restores the routing). A
  potentiometer is placed into a wire.
- A symbol can be turned in 90° steps (R, Shift+R); its writing stays upright. Input weights (1 or 10) are set per
  input with a right-click.
- Every change is live (section 2). The status bar shows SIM or the board,
  the frame rate and the number of input terms in use.

### 6.2 Potentiometers

- The setting is shown in the circle (0.500). Mouse wheel for coarse steps,
  Shift + wheel for fine steps, or type the value.
- Every potentiometer can carry a name (*k spring*, *d damping*) shown beside
  it.

### 6.3 Run control

IC, OP, HOLD, REP and Single run as backlit keys (section 6.8); REP times; the
global time scale as a rotary switch; halt on overload. Overload lamps light
on the symbols themselves and on the rack's modules.

### 6.4 Scope and DVM

- Four channels; a wire is put on a channel by clicking it (its colour then
  shows the channel).
- Time display and XY display, triggered on the start of each run; in REP the
  traces of the last runs fade out like a persistent screen.
- One time base for every mode (added 2026-12-13): the sweep length is a fixed
  time or "= OP time" (the default). In manual OP the sweeps after the first
  start when channel A rises through zero; with A off, or no zero crossing
  within one sweep length, the sweep runs free (AUTO). The screen shows the
  time per division, the sweep length and the trigger.
- Hovering over a wire shows its value (DVM). Cursors, export as CSV and PNG.

### 6.5 Scaling help

After a run, every element shows its peak value. Elements above 0.9 MU are
marked, and an overloaded one names the wire where the scale factor has to
change: the Scaling tab gives each integrator, summer or multiplier above 0.9
MU (or below 0.1 MU) a factor c that brings its peak to about 0.8 MU, and the
cords where it goes: the cords into it (and its IC) × c, the cords it feeds
× 1/c, as new potentiometer settings or weights. Selected, these cords are
highlighted on the panel. In REP the help uses the last complete run.

The Equations tab shows the equations of the patch, derived from the drawing:
potentiometers, summers and multipliers written out, so every integrator's
derivative is a polynomial in the integrator outputs (and function,
comparator, generator and input values), with every inversion, weight and time
scale; to check a patch against the problem it should solve.

### 6.6 Offline simulator

A C# engine, bit-exact with the FPGA (same formats, same order, same
limiting). It runs the IDE without a board and is the reference for the RTL
tests (7).

### 6.7 Files and examples

Patches are saved as readable JSON files. Example library: harmonic
oscillator, damped mass-spring, pendulum (sin from a function generator), Van
der Pol, Duffing, Lorenz, Rössler, predator–prey, bouncing ball (comparator),
heat conduction in a rod (method of lines). Help on every element (F2) and the
manual (F1), as in the earlier apps.

### 6.8 Two views and the instrument look (added 2026-12-13)

The user asked for a second interface after the classic machines (modules in a
rack, banana jacks and cables, backlit keys, nixie tubes) and for an
instrument look of the editor. A clickable mockup of both was approved first.
The design is original: no maker's names, marks or panel layouts are copied.

- **One patch, two views.** The patch editor (F9) and the rack (F10) show the
  same document; a change in one is a change in the other, with one undo
  history. The view is not saved with the patch.
- **Shared kit** (`Retro.cs`), drawn as shaded vectors: raised panels and
  screws, lamps with a halo, keys with a lamp in the cap, skirted knobs, banana
  jacks and plugs, nixie tubes (Bahnschrift Light, an orange glow).
- **Front panel** for both views: the mode keys IC, OP, HOLD, REP, SINGLE lit
  in their colours; IC and OP times; rotary switches for the global time scale
  and the sweep (click, Shift+click or right click back, mouse wheel); OP and
  overload lamps with halt; the scope display; a six-tube nixie voltmeter
  showing whatever the mouse points at, else the selected (editor) or
  addressed (rack) element; the view keys PATCH and RACK. Warm grey on the
  rack, cool instrument grey on the editor.
- **Editor:** blueprint paper with a 40-unit grid; symbols with a light
  gradient and a soft shadow (on symbols and cords alike); overload lamps with
  a halo; the value tip as a dark plate with amber figures; the module drawer
  as raised keys. View → Dark panel keeps the flat dark look.
- **Scope:** a CRT in a bezel, a curved green-black face, traces with a
  phosphor halo, a faint reflection.
- **Rack:** every module of the machine has its fixed place in coloured
  fields: integrators, multipliers, functions; summers 1–16, comparators,
  references; summers 17–32, generators, analog inputs, the scope's four
  channel jacks; potentiometers 1–32 and 33–64 with ten-turn dials and
  counters. Jack collars: red outputs (three bused jacks per module,
  potentiometers two; more cables stack on them), black inputs, yellow IC,
  the trace colour for the scope. Weighted inputs have a tag that shows the
  plugged cable's weight (click: 1 or 10). Cables hang in a curve that sags
  with its length and are coloured by length (yellow, red, blue, black), with
  a shadow. A module not in use is dimmed; plugging a cable into it puts it
  on the patch, and its symbol goes where the editor has room. Dragging a
  cable out of its input carries it to another jack or leaves it out; a
  double click pulls it; a reference's switch sets ±1; the wheel turns a
  dial; a module's name puts it on the voltmeter; right click gives the same
  menus as in the editor (without typing in place and turning).

### 6.9 The configurable rack (D10, after release 1.0)

The rack of 6.8 shows every module the machine has, about 1,300 × 720
units, most of it dimmed. D10 makes it a rack the user fills.

- **Rack and rows.** An empty rack of rows, each 24 units wide (one unit =
  48 px: a module column of 44 px and the gap between modules) and 248 high (the amplifier height), like the
  rails of a 19-inch rack. Rows grow as needed; there is always one empty
  row at the bottom to place into.
- **Fixed section.** The top row is not the user's: the scope's four channel
  jacks (outputs IO0..IO3 on the board) and the analog inputs A0..A8. The
  board support package (6.11) adds the board's switches, buttons and LEDs
  there.
- **Library.** A drawer on the left of the rack view (where the editor has its
  palette) lists the modules, each with its width and how many of its
  elements are left (not on any module of the rack):

  | Module | Width | Holds |
  |---|---|---|
  | Integrator, 4 integrators | 1, 4 | I |
  | Summer, 4 summers | 1, 4 | S |
  | 4 potentiometers, 8 potentiometers | 2, 4 | P, two above each other per unit |
  | Multiplier, 4 multipliers | 1, 4 | M |
  | Function generator | 1 | F |
  | Comparator | 1 | C |
  | Signal generator | 1 | G |
  | 4 references | 4 | R |

- **Placing.** Drag a module from the drawer onto a row; it snaps to the unit
  and does not overlap. It takes the lowest element numbers that are on no
  module yet (a second "4 integrators" holds I5..I8). Its elements are dimmed
  until the patch uses them, as now. A module's plate (its name strip) drags
  it to another place; right click: Remove module. A module whose elements
  are in use is removed only with them and their cables, after asking; Undo
  brings it all back.
- **The rack never limits the patch.** Placing a symbol in the editor whose
  element is on no module adds a single module for it in the first free
  place; opening a patch does the same for its elements.
- **Saved with each patch** (decided by the user): the file gets a `rack`
  entry, a list of modules with row, unit and element names. A patch file
  without one (older files, the examples) gets a compact rack made for it:
  its elements in blocks, in the order of the fields of 6.8. **File → New**
  starts from the rack of the patch that was open, with nothing in use.
- The engine, the board and SIM are unchanged; the rack is only a view and
  part of the patch file.

**Built** (2026-12-13, IDE 1.1.0): `RackSetup`, `RackModule`, `RackModuleType`
and `RackPlan` in the panel library (`Rack.cs`), the `rack` entry in the patch
file, the layout and the library drawer in the IDE. Potentiometer blocks hold
their elements row by row (P1 P2 / P3 P4), half a row high each. A module
moved onto a row below the others closes up the empty rows between. Unit
tests (`RackTests`: every example's compact rack, names, places, moving,
removing, the file, a new patch) and the IDE self-test (placing from the
library, plugging, moving by the plate, removing in use, undo of all, a new
patch) pass.
### 6.10 Named potentiometer parameters (D11, after release 1.0)

A potentiometer sets a coefficient a between 0 and 1. In a problem it usually
stands for a physical parameter: the spring's stiffness, the damping, an
initial height. D11 lets the user say so.

- **Parameter.** A potentiometer may carry a name (the label it already had,
  such as "k spring"), a unit (N/m) and a range: a maximum and optionally a
  minimum, in the parameter's own units.
- **Full scale.** With a range, the dial's travel 0 … 1 covers 0 … maximum:
  a = value / maximum. The minimum only limits the dial, the wheel and typed
  values (a ≥ minimum / maximum); it does not shift the scale, so a = 0 stays
  value 0 and the patch's scaling is not touched. 0 ≤ minimum < maximum.
- **Nothing changes below the IDE.** The engine, the board and SIM see only a,
  as before; a patch with parameters runs bit-exact as one without.
- **Where the value shows.** With a range, the parameter's value replaces a
  wherever the user reads or sets the potentiometer:
  - the symbol in the patch editor (the value in the circle, name and unit
    below), double click types a value in the parameter's units;
  - the rack's ten-turn dial: the counter shows the value, the plate the
    name;
  - the voltmeter, when it is on the potentiometer: the value, with name and
    unit in its caption (the output voltage stays in the tooltip);
  - the tooltip: output, a, and "name = value unit (minimum … maximum)";
  - the equations: a section "Parameters" lists every named potentiometer
    with its value and how it maps to a.
- **Editing.** The element's menu (patch editor and rack) has
  **Parameter…**: a dialog with name, unit, minimum and maximum. An empty
  maximum means no range: the potentiometer shows a again. Setting a range
  keeps a, so the value shown is a × maximum; a below the new minimum is
  raised to it.
- **File.** `unit`, `minimum` and `maximum` beside `label` in the element;
  checked on load (maximum > 0, 0 ≤ minimum < maximum).
- **Example.** The damped mass-spring system names its parameters: k spring
  0 … 100 N/m, d damping 0 … 10 N·s/m, x(0) 0 … 1 m (m = 1 kg).
### 6.11 The board support package (D10, after release 1.0)

A board brings more than the machine: the Arty Z7-20 has two slide switches,
four push buttons and two RGB LEDs that FANACOM does not use yet (its four
green LEDs are the lamps). The board support package (BSP) makes them
elements of the patch.

- **Elements.** Three new kinds, named as printed on the board:

  | Element | Count | Ports | Value |
  |---|---|---|---|
  | Switch SW0, SW1 | 2 | output | +1 MU when on, otherwise the off value |
  | Button BTN0 … BTN3 | 4 | output | +1 MU while pressed, otherwise the off value |
  | LED LD4, LD5 | 2 | inputs r, g, b | each colour's brightness follows its input |

  The **off value** is chosen per element: 0 (a step: the switch puts +1 into
  a sum) or −1 (a control: a comparator's c ≥ 0 tells on from off).
  An LED's colour is dark at 0 MU and below and full at +1 MU; in between the
  brightness follows the value (sigma-delta, as the outputs, dimmed to a
  quarter of the LED's full current: the Arty's RGB LEDs are glaring).
- **In SIM** a click on a switch toggles it, a button is pressed while the
  mouse holds it; the LED symbols glow in the colour of their inputs. In the
  rack they are a fixed field "ARTY Z7" beside the analog inputs: two toggle
  switches, four push buttons, two LED windows.
- **On the board** the wrapper reads the pins (two flip-flops for the clock
  domain, 10 ms debounce for the buttons) and writes the value into the
  element's slot through the engine's write queue, like an analog input,
  when it changes and when the map is written. Clicks in the IDE then do
  nothing; the symbols show the board's pins.
- **Wrapper maps** (beside 4.10; wrapper version 3.1):

  | Address | Write | Read |
  |---|---|---|
  | 0xF040 + k | switch/button k (SW0, SW1, BTN0..BTN3): [7:0] value slot, [8] on, [9] off value −1 (else 0) | as written, [16] the pin |
  | 0xF050 + j | LED colour j (LD4 r, g, b, LD5 r, g, b): [7:0] the slot it shows, [8] on | as written, [31:16] its code |

- **LEDs and the engine.** The engine gets one more output: its writeback
  (slot and value, one clock each time a result is written), as it has the
  comparators' decisions for the pins. The wrapper keeps the value of the
  slots its LEDs show. Nothing in the engine's computation changes; SIM stays
  bit-exact. An LED input whose source has no computed slot (a
  potentiometer, a reference, a switch, an input) gets a ×1 scale element,
  as a scope channel on a potentiometer does.
- **Board profile.** The IDE takes the periphery from the board's profile;
  the Arty Z7-20's is the only one for now (D9's MAX1000 brings its own:
  eight LEDs, one button). The patch file needs nothing new: the elements are
  elements like any other.
- **Checks.** The AXI testbench drives the switch and button pins and checks
  their slots, and checks an LED's code against its slot. `BoardCheck io`
  reads the pins (moving a switch is the user's part) and lights the LEDs in
  turn.
## 7. Verification

- **C# engine:** unit tests per element (limits, overload, ordering, modes);
  every example against a double-precision Runge-Kutta reference within a
  stated tolerance.
- **RTL:** a unit testbench of the engine alone, fed with tables and inputs
  from the C# model and compared **bit-exact** over a few thousand frames.
  No long full-system simulations.
- **Board:** the same patch in SIM and on the board, captures compared
  bit-exact. Analog outputs checked with an oscilloscope (frequency, amplitude,
  XY shapes).

## 8. Phases

| Phase | Content | Done when |
|---|---|---|
| 1 | C# engine and tests; measurements for D2 and D6 | examples meet the accuracy goal; formats and method chosen |
| 2 | IDE offline: patch panel, potentiometers, modes, scope, files, examples | the user has patched and run the examples in SIM and approved the look |
| 3 | RTL engine with its unit testbench | bit-exact with the model; timing met at 200 MHz (or the fallback) |
| 4 | Board: block design, ARM program, protocol; IDE connects | the examples run live on the board, captures bit-exact with SIM |
| 5 | Outside world: DAC to the oscilloscope, XADC inputs, comparator pins | Lorenz attractor on the oscilloscope in XY; a real signal through a patched filter |
| 6 | Continuous streaming (faster serial or Ethernet), startup patch in flash | continuous OP on the IDE scope; the board runs a patch without a PC |
| 7 | Manual, help, release | published release |
| 8 (option) | Hybrid: the engine beside the dual-core Forth, Forth words to set potentiometers, start runs and read results | decision D1 |

Each phase is confirmed by the user before the next starts.

## 9. Risks

- **200 MHz** for BRAM, two DSP48 stages and the limiter may need extra
  pipeline stages; the fallback is 100 MHz with a 2 µs frame. *Phase 3:* met
  for the engine alone with +0.075 ns. *Phase 4:* met in the full design with +0.002 ns, no margin left (4.9).
- **Integration error** differs from a real machine's (drift, offset and
  bandwidth limits there; discretisation here). Stiff problems and very high
  time scales (k0 = 1000 with weight 10 gives 10⁴/s, ω·h = 0.01) need the
  measurements of phase 1.
- **Serial bandwidth** limits continuous OP on the IDE scope until phase 6.
- **DAC quality** decides how good the oscilloscope picture is; the
  oscilloscope needs an XY mode.

## 10. Open decisions

| # | Question | Options | Recommendation |
|---|---|---|---|
| D0 | Name, repository | working title *FPGA Analog Computer*; public or private | **decided 2026-12-13: FANACOM** (FPGA analog computer), public repository github.com/andiepp/FANACOM |
| D1 | Standalone or hybrid | (a) own bitstream, ARM program and IDE; (b) inside the dual-core Forth firmware | (a) first, with the engine as a self-contained AXI-Lite block, so phase 8 can add it to the Forth firmware |
| D2 | Element counts, number formats, lanes | section 3.2 and 4.4 | **decided 2026-12-12:** counts as in 3.2; values Q2.30, coefficients Q5.20, states Q2.46; 2 MAC lanes (measured, phase1-report.md) |
| D3 | DAC for the oscilloscope | Digilent Pmod DA2 (2 × 12 bit) or two Pmod DA3 (16 bit) on the fast Pmods; a dual parallel high-speed DAC module on the shield; R-2R ladder; sigma-delta outputs on shield pins with RC filters | **phase 5, 2026-12-13:** sigma-delta outputs on IO0..IO3 with RC filters (nothing to buy, 4.10); a Pmod DAC can be added later |
| D4 | Host link | serial port with one capture per run; faster serial (to be tested on the board's FTDI); Ethernet | serial for phases 2 to 5, Ethernet in phase 6 |
| D5 | IDE technology and look | WPF on .NET 10 with the classic symbols | **decided 2026-12-12: classic symbols**; WPF as in the earlier apps |
| D6 | Integration method, frame rate | Euler, semi-implicit, Heun; 1 MHz or 500 kHz | **decided 2026-12-12:** semi-implicit, 1 µs frame; fallback 2 µs with the same method |
| D7 | Sign convention | classic inverting summers and integrators; non-inverting option | classic only, as on the real machines |
| D8 | Frame for patches that do not fit 1 µs (4.8) | refuse them; 2 µs for all patches; per patch: 1 µs when the clock estimate fits, else 2 µs | **decided 2026-12-13:** per patch, chosen by the IDE from the clock estimate and shown in the status bar |
| D9 | A second, low-cost board | none; the MAX1000 (Intel MAX 10 10M08) | **decided by the user 2026-12-13: the MAX1000 as a low-cost entry board**: a smaller machine (about 8 integrators, 16 summers, 2 generators, 2 function tables, one MAC lane, 2 or 5 µs frame), the same number formats (SIM stays bit-exact for it), the same serial protocol done in logic, the IDE following the board's profile; a fit study in Quartus first, its place in the phases still open. **Fit study 2026-12-13:** the Arty's engine needs 2.2 times the 10M08; **the user chose a serial engine** (section 4.12) |
| D10 | Configurable rack and board support | the rack as now (every module of the machine in a fixed place); an empty 19-inch-style rack filled from a module library | **decided by the user 2026-12-13:** an empty rack filled from a library of modules (single elements and blocks such as 4 potentiometers), a fixed section for the scope's channels and the board's own periphery; **the rack's arrangement is saved with each patch** (a new patch starts from the last rack); a board support package per board (identified by its hello) brings its periphery as rack modules and palette elements (Arty Z7: SW0/SW1, BTN0..3, LD4/LD5, the analog inputs, outputs and comparator pins); placing a symbol the rack has no module for adds one; after phase 6, together with D9's board profile. **Rack built 2026-12-13** (IDE 1.1.0, section 6.9); **board support package built 2026-12-13** (IDE 1.2.0, wrapper 0x00030001, section 6.11) |
| D11 | Named potentiometer parameters | a potentiometer is a coefficient 0..1 | **asked by the user 2026-12-13:** a potentiometer may carry a parameter name and optionally a range in the parameter's own units (and a unit); the dial, the editor and the voltmeter show the parameter's value. **Mapping decided 2026-12-13: full scale**: coefficient = value / maximum, the dial's travel 0..1 covers 0..maximum, the minimum only limits the dial and typed values; nothing changes in the engine (SIM stays bit-exact). **Built 2026-12-13** (IDE 1.1.0, section 6.10) |

## 11. References

- Bernd Ulmann: *Analog Computing*, 2nd ed., De Gruyter Oldenbourg, 2022.
- Bernd Ulmann: *Analog and Hybrid Computer Programming*, De Gruyter, 2020.
- Granino A. Korn, Theresa M. Korn: *Electronic Analog Computers*, McGraw-Hill, 1956.
- Wolfgang Giloi, Rudolf Lauber: *Analogrechnen*, Springer, 1963.
- Digilent: Arty Z7 Reference Manual.
- AMD: *Zynq-7000 SoC Technical Reference Manual* (UG585), *7 Series DSP48E1
  Slice* (UG479), *7 Series XADC* (UG480).
