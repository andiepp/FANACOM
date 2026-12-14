# FANACOM — the MAX1000's accelerometer as patch inputs

**Approved 2026-12-14 with D12 … D17 as proposed (section 9); built and tested in simulation, in the
IDE and on the board (section 10). Not yet in the board's configuration flash or a release.**

Dr. Andreas Eppinger

## 1. What it adds

The MAX1000 carries a 3-axis MEMS accelerometer, an ST LIS3DH, wired to the MAX 10 by SPI. This
adds it to the entry board's own periphery (D10's board support, section 4.12): three new patch
elements, one for each axis, that bring the measured acceleration into a patch as values, like
the analog inputs A0 … A7. The MAX1000 then has inputs that need nothing on the bench: tilt the
board and the patch sees it. Examples it makes possible: a pendulum or a ball on a tilting plane
driven by the board's own tilt, a spirit level on the LEDs, a vibration measured through a
filter of integrators.

Only the MAX1000 has the chip; the Arty Z7 has no accelerometer, so the elements are not in its
palette (like the Arty's switches are not in the MAX1000's).

## 2. The chip on the board

| Signal | MAX 10 pin | LIS3DH |
|---|---|---|
| SEN_CS | L5 | CS (low = SPI selected) |
| SEN_SPC | J6 | SPC, the serial clock |
| SEN_SDI | J7 | SDI, data into the chip |
| SEN_SDO | K5 | SDO, data from the chip |

The chip's two interrupt outputs are not needed. The pins are 3.3 V LVTTL like the others.

**The chip, from ST's datasheet** (checked: section 8): SPI mode 3 (SPC high while idle, data
taken on the rising edge), at most 10 MHz; an address byte (bit 7 = read, bit 6 = the address
counts up) and then data. Registers used: `WHO_AM_I` (0x0F, reads 0x33), `CTRL_REG1` (0x20:
output data rate, low-power mode, axes on), `CTRL_REG4` (0x23: block data update, full scale,
high-resolution mode), the six output bytes `OUT_X_L` … `OUT_Z_H` (0x28 … 0x2D, two's
complement, left-justified in 16 bits). In high-resolution mode the values have 12 bits; the
output data rates go up to 1.344 kHz there (5.376 kHz with 8 bits in low-power mode).

## 3. In the FPGA

A small unit `fpga/max1000/max1000_accel.sv` beside the board's other periphery in
`fanacom_max1000.sv`, in the engine's 100 MHz domain:

- **SPI master:** mode 3, SPC = 100 MHz / 16 = 6.25 MHz, one transfer at a time: an address byte
  and up to six data bytes (a 56-bit shift register would do; a byte counter is smaller).
- **Sequencer:** after reset it reads `WHO_AM_I` (the chip is present when it reads 0x33), writes
  `CTRL_REG4` and `CTRL_REG1`, and then reads the six output bytes in one burst, again and again
  at the data rate (D14). A read takes 7 × 8 SPC periods = 9 µs, far below a sample period.
- **Into the patch:** each axis that is on (its map, section 4) writes its new value into its
  value slot through the engine's queue, as the analog inputs do: Q2.30 = the 16-bit reading
  << 15 (so ±full scale = ±1 MU, D13). Between readings the slot holds the last value.
- **Size:** the 10M08 is at 7,661 of 8,064 logic elements (95 %) with FANACOM. The unit is
  estimated at 200 … 280 logic elements: the SPI master and sequencer about 120, three 16-bit
  results with their maps about 100, the queue's request about 30. That fits, but closely; if
  the fitter or the 100 MHz timing fails, the fallback is to share the analog inputs' map RAM
  and queue request (the axes as inputs 8 … 10) and to drop the result counters.

## 4. Registers (engine addresses, outside world)

Continuing the MAX1000's map (`fanacom_max1000.sv`'s header):

| Address | Write | Read |
|---|---|---|
| 0xF060 + k | axis k (0 X, 1 Y, 2 Z): [7:0] slot, [8] on | [15:0] the last reading (signed), [31:16] readings since the start |
| 0xF063 | [1:0] full scale (0 ±2 g, 1 ±4 g, 2 ±8 g, 3 ±16 g) | [7:0] `WHO_AM_I` as read, [8] present, [9] running, [17:16] full scale |

A write of 0xF063 makes the sequencer configure the chip again. The data rate is fixed by D14,
so the register has no field for it. The board's hello gives logic version 1.1 (0x00010001) with
the unit; with an older configuration the IDE writes the axes' SIM values into their slots, as it
does for the Arty's switches on an image without the board support package.

## 5. In the IDE

- **Elements:** a new kind `Accel`, three of them on the MAX1000 (`Capacity.Accels = 3`, 0 on the
  Arty), named `AX`, `AY`, `AZ` (D12); an output each, no input. On the panel a symbol of their
  own (a small box with an arrow along its axis, a dot for Z); in the rack a field
  ACCELEROMETER in the fixed row beside the MAX1000's own field, with AX, AY, AZ, the value and
  the chip's full scale (as built: the chip is part of the board, like its button and LEDs, so it
  sits in the fixed row rather than in a module of the library).
- **Setting:** the full scale is one setting for all three (one register in the chip); it is the
  patch's (saved with it), chosen in the rack module or the element's dialog (D13).
- **SIM:** an axis is a value you set, like an input's (the SIM has no board to tilt); default 0,
  for AZ the 1 g of a board lying flat (0.5 MU at ±2 g).
- **Board:** loading a patch writes the maps and the setting; the voltmeter and the scope show the
  axes like any value.
- **Equations and scaling:** an axis appears as a source with its scale written out, for example
  `AX = a_x / 2 g`.
- **Example:** "MAX1000: tilt the board" (D16).

## 6. Tests

**In simulation:**

- **T1, the unit** against a model of the LIS3DH at its pins (mode 3 receiver, register file,
  auto-increment, `WHO_AM_I`): the start sequence, the burst reads, the values into the slots
  with the right scale and sign, a missing chip (SDO stays high: present = 0, nothing written),
  a new setting.
- **T2, the board's testbench** (`run_sim` for the MAX1000): the engine's vectors unchanged and
  passing, the registers 0xF060 … 0xF063 through the serial protocol.
- **Panel tests:** naming and MAX1000 only, the maps, the saved setting, rack module, equations.

**On the board:**

- **T3, presence and rate:** `WHO_AM_I` = 0x33, present, running; the reading counter over 10 s
  gives the data rate.
- **T4, gravity:** the board lying flat: AZ ≈ +1 g, AX and AY ≈ 0; on its edges: ±1 g on AX and
  AY in turn (sign and axis as printed on the board's layout, which tells which way is X).
- **T5, noise:** board at rest, 10 s: RMS of each axis (expected a few mg in high-resolution mode).
- **T6, in a patch:** AX into an integrator with the scope: tilting the board moves the trace; the
  example patch.
- **T7, regression:** the IDE's tests, the serial engine's vectors, timing at 100 MHz.

## 7. Where it goes

FANACOM first (its repository holds the MAX1000 entry board's design), in this
order: datasheet check, the unit and T1, the board top and T2, the fit and timing, the IDE's
elements, rack module and SIM, the board tests T3 … T6, the manual's MAX1000 section, a release.
A project that carries a copy of FANACOM's IDE and also drives the MAX1000 can take the change
over afterwards (D17).

## 8. ST's datasheet, checked

1. **SPI:** mode 3 (SPC high while idle, the chip takes SDI on the rising edge and drives SDO on
   the falling edge), SPC at most 10 MHz; CS setup 5 ns, CS hold 20 ns, SDO valid at most 50 ns
   after the falling edge, held at least 5 ns. The address byte: bit 7 read, bit 6 the address
   counts up, bits 5:0 the address; SDO from the 9th clock on. The unit runs SPC at 6.25 MHz and
   samples SDO at the pin about 100 ns after the falling edge (two synchroniser clocks of the
   12), inside the chip's window of 50 … 165 ns; T1 passes for SDO delays up to 90 ns.
2. **Start:** the unit waits 5 ms after the configuration before the first transfer; the first
   valid reading comes 7 / ODR after `CTRL_REG1` (5 ms at 1.344 kHz in high-resolution mode).
   `BDU` (block data update) keeps the output registers of a reading until its high bytes are
   read, so the burst of six bytes is one reading.
3. **Modes:** `CTRL_REG1` = 0x97 (1.344 kHz, normal power, X, Y, Z on); `CTRL_REG4` = 0x88 | fs<<4
   (BDU, high resolution: 12 bits, bandwidth ODR/9 ≈ 150 Hz). Sensitivity at ±2 g: 1 mg per digit
   of 12 bits (high resolution), 4 (normal), 16 (low power); it doubles with each full scale.
4. **Zero offset:** typically ±40 mg (0.02 MU at ±2 g). Small enough to leave to the patch (D15).

**The unit's poll.** It reads `STATUS_REG` alone every 41 µs (4096 clocks), 17 times a reading
period, and only when `ZYXDA` is set the six output bytes in one burst (9 µs). The chip updates the
axes one after the other and sets `ZYXDA` when all three are new: read right after it, the bytes
are one whole reading, and the next reading (744 µs later) cannot arrive during the burst, whose
read of `OUT_Z_H` clears `ZYXDA`. *(The first version read `STATUS_REG` and the data in one burst
and took changed bytes as a new reading too; on the board it counted 2,892 readings a second,
because a poll between the axes' updates saw changed bytes before `ZYXDA`. The chip model now
updates its axes 3 µs apart, and T1 checks that every reading is whole and none arrives during a
data read.)*

## 9. Decisions for the user

| # | Question | Proposed |
|---|---|---|
| D12 | Element names | **`AX`, `AY`, `AZ`** (three elements of one kind). Alternative: numbered like the other elements (`AC0` … `AC2`) |
| D13 | Scale | **±full scale of the chip = ±1 MU**, full scale per patch (±2 g by default: 1 g = 0.5 MU). Alternative: fixed ±2 g |
| D14 | Data rate and resolution | **1.344 kHz, 12 bits (high-resolution mode).** Alternatives: 400 Hz (less noise), 5.376 kHz with 8 bits (low-power mode) |
| D15 | Zero offset | **none in the FPGA**: a patch that needs it subtracts a constant (a potentiometer on +1). Alternative: an offset register per axis, set by a "level" command in the IDE |
| D16 | Example | **"MAX1000: tilt the board"**: a ball on a tilting plane (AX into two integrators, position on the scope and the LEDs). Alternative: a spirit level on the LEDs only |
| D17 | Copies of the IDE elsewhere | **take it over after FANACOM's release**, in their own step. Alternative: FANACOM only |
| — | When | after the user's approval; FANACOM's repository has the MAX1000's design, so the work starts there |

## 10. As built (2026-12-14)

- **RTL:** `fpga/max1000/max1000_accel.sv` (SPI master and sequencer), registers 0xF060 … 0xF063
  and the writes into the slots in `fanacom_max1000.sv` (an axis's reading waits for the write
  port like the button's and is never replaced by an ADC result), pins L5, J6, J7, K5 in
  `build_max1000.tcl`. Logic version 1.1.
- **T1** (`fpga/sim/run_accel_sim.ps1`, `tb_accel.sv` with `lis3dh_model.sv`): the start, WHO_AM_I,
  CTRL_REG4 = 0x88 and CTRL_REG1 = 0x97, every reading the model makes published once, whole and in
  order (the model's axes updated one after the other), none during a data read, a new full scale (CTRL_REG4
  = 0xA8), no chip (WHO_AM_I 0xFF, not present, tried again), the chip's SPI timing: PASS at SDO
  delays of 10, 50 and 90 ns; fails at 130 ns, as expected.
- **T2** (`run_max1000_sim.ps1`): the serial protocol's checks unchanged, the registers through
  the protocol, AX and AZ into their slots, AY off, the full scale ±4 g, the engine reset clearing
  the maps: ALL PASS.
- **Fit:** 7,868 of 8,064 logic elements (98 %, about +200 for the unit and its registers). Paths in
  the engine's multiplier miss 100 MHz at 85 °C with some fitter seeds (default seed 1: −0.31 ns);
  seed 3, now the build script's default, meets it: setup slack +0.30 ns at 85 °C, hold +0.11 ns.
- **Version check:** the MAX1000's hello sends its logic version in the firmware field (it has no
  firmware); the IDE and BoardCheck look there for 1.1.
- **IDE:** element kind `Accel` (AX, AY, AZ; MAX1000 only), the rack's ACCELEROMETER field, the
  symbol, the full scale per patch (`Run.AccelFullScale`, saved), the equations, SIM values, the
  maps written by the IDE's board connection, the example "MAX1000: tilt the board". Panel tests
  92/92 (6 new), engine tests 52/52, the IDE's self-test PASS.
- **Board (2026-12-14, the configuration loaded by JTAG into RAM; `BoardCheck <port> accel`, `tilt`):**
  - T3: WHO_AM_I 0x33, present, running, 12-bit readings; 1,358 … 1,363 readings a second (1,344
    nominal, +1.4 %: the chip's oscillator).
  - T4: flat, components up: AZ +1.002 g, AX +0.025 … +0.029 g, AY −0.012 g (the zero offset); on
    the LED edge AX −0.956 g; USB connector up AY +0.966 g. So +X points towards the LED edge, +Y
    towards the USB connector, +Z out of the component side (an axis reads +1 g pointing up).
  - T5: at rest, noise AX 7, AY 5, AZ 13 mg RMS (more than the datasheet's density suggests; desk
    and supply included). Small against a patch's signals; a lag smooths it where needed.
  - T6: the tilt example through the IDE's board connection, board flat: AX in its slot +0.013 MU
    (the register +0.017, the SIM value 0.1 not used), the ball rolled into the right wall (x =
    +0.78): PASS.
