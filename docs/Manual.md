# FANACOM — the FPGA analog computer

**User manual, version 1.4**

Dr. Andreas Eppinger

## 1. What FANACOM is

FANACOM is a digital analog computer. It is programmed the way the classic
electronic analog computers of the 1950s to 1970s were: integrators, summers,
coefficient potentiometers, multipliers, function generators and comparators
are patched together, the potentiometers are set, and the result appears on an
oscilloscope while the problem runs. You can change a cord or turn a
potentiometer at any time, and the machine answers immediately.

It has two parts:

- **The IDE** on a Windows PC: a patch panel with the classic symbols, a rack
  view with banana jacks and cables, a front panel with the mode keys, a scope
  and a voltmeter. It contains **SIM**, a model of the machine that runs on the
  PC, so you can work without any hardware.
- **The machine** on a Digilent **Arty Z7-20** board (Zynq-7020). Its FPGA
  holds an engine that recomputes the whole patch once every microsecond, in
  real time. It drives an oscilloscope through four analog outputs, reads nine
  analog inputs and can run a patch on its own, without a PC.
- Or, as a low-cost entry board, the **MAX1000** by Trenz Electronic (Intel
  MAX 10). It holds a smaller machine (half the Arty's, section 9.8) that
  recomputes the patch every 2, 5 or 10 µs, with four analog outputs and eight
  analog inputs.

Inside, FANACOM is digital: fixed-point arithmetic, deterministic to the last
bit. The same patch gives exactly the same numbers in SIM and on the board.

### 1.1 What you need

| For | You need |
|---|---|
| The IDE and SIM | A Windows 10 or 11 PC (64 bit). Nothing else. |
| The machine | A Digilent Arty Z7-20 board, a micro-USB cable, and the AMD Vitis 2023.2 tools to load the board's flash once |
| Or the entry machine | A Trenz Electronic MAX1000 board, a micro-USB cable, and the Intel Quartus Prime Lite programmer (free of charge) to load it |
| The analog outputs | An oscilloscope (with XY mode for phase portraits) and four RC low-pass filters (a resistor and a capacitor each, section 9.4) |

## 2. Getting started

### 2.1 Installing the IDE

Unpack the IDE archive into a folder of your choice and start `FANACOM.exe`.
There is no installer and nothing to set up; the IDE brings its own .NET
runtime. Put a shortcut on the desktop if you like.

### 2.2 The first run

When FANACOM starts, it runs SIM with an empty patch. Choose
**Examples → Harmonic oscillator**. The patch appears on the panel, and the
scope shows two sine waves: the position x (channel A, yellow) and the velocity
(channel B, blue), repeated every 3 seconds.

Now try the following:

1. Point at the potentiometer **P1** (the circle showing 0.395) and turn the
   mouse wheel. The frequency changes while the waves run.
2. Point at a cord. The voltmeter (the nixie tubes at the top right) shows its
   value.
3. Press **F8** (IC): the machine stops and sets the initial conditions.
   Press **F5** (OP): it computes. Press **F6** (REP) to repeat runs again.
4. Press **F10** for the rack: the same patch as modules with banana jacks and
   cables. **F9** returns to the patch editor.

Every example has a short explanation in the **Notes** tab below the scope.

![The patch editor with the harmonic oscillator](images/editor.png)

## 3. How an analog computer works

### 3.1 Machine units

Every value in the machine lies between −1 and +1 **machine unit** (MU). On a
classic machine this was ±10 V or ±100 V. A problem is **scaled** into this
range: a position of ±2 m may become x/2, a speed of ±50 m/s may become v/50.
Choosing these factors is part of programming an analog computer (section 7).

A value above 1 MU lights the element's **overload lamp**. Values are limited
at ±1.25 MU, as an amplifier limits at its supply voltages, so an overloaded
patch shows clipped curves.

### 3.2 Inverting elements

Summers and integrators **invert**, as their operational amplifiers did. A
summer gives −(x1 + x2 + …), and an integrator gives −∫(x1 + x2 + …) dt. A
summer with one input is an **inverter**: it is the only way to change a sign.
Most patches therefore alternate integrators and inverters.

### 3.3 Weights and potentiometers

Each input of a summer, integrator or comparator has a **weight** of 1 or 10.
A **coefficient potentiometer** multiplies by a setting between 0 and 1.
A coefficient of 3.5 is therefore a potentiometer at 0.35 into an input of
weight 10; a negative coefficient needs an inverter.

### 3.4 Modes

| Mode | Key | What happens |
|---|---|---|
| IC (initial condition) | F8 | Integrators hold their initial value: the output is −IC. |
| OP (operate) | F5 | The machine computes. |
| HOLD | F7 | Integrators stop and keep their values; everything else keeps computing. |
| REP (repetitive operation) | F6 | IC and OP alternate automatically, with the times set under RUN TIMES. The scope shows a steady picture. |
| SINGLE | — | One run: IC, one OP period, then HOLD. |

**halt** next to the overload lamp switches to HOLD at the first overload, so
the moment of the overload stays on the screen.

### 3.5 Time

The machine computes in real time: an integrator with time scale 1 integrates
over real seconds. Each integrator has a **time scale k0** of 1, 10, 100 or
1000 (right click on it), which makes it that many times faster. The **TIME
SCALE** switch on the front panel multiplies all of them (the product is at
most 1000). The signal generators keep their frequency.

The engine computes one **frame** every 1 µs. A very large patch needs more
of the engine's clocks than fit into 1 µs; the IDE then uses a 2 µs frame
for it and shows that in the status bar.

## 4. The elements

The palette on the left (**MODULES**) shows each element type and how many
are still free, because the machine is finite, as the real ones were.
Every element carries the name of its place in the machine (I1 … I16, S1 …
S32, and so on). **F2** shows help for the selected element.

| Element | Count | Function |
|---|---|---|
| Integrator (I) | 16 | y = −(IC + k0·∫ Σ wᵢ·xᵢ dt). Four inputs and an IC jack on top. Time scale k0 = 1, 10, 100, 1000. |
| Summer / inverter (S) | 32 | y = −Σ wᵢ·xᵢ. Four inputs. |
| Potentiometer (P) | 64 | y = a·x, 0 ≤ a ≤ 1. It can stand for a named parameter, such as *k spring* in N/m (section 5.4). |
| Multiplier (M) | 8 | y = x1·x2, not inverting. 0.5 × 0.5 = 0.25. |
| Function generator (F) | 4 | y = f(x) for x from −1 to +1, from a table of 1025 points with linear interpolation. Functions: sin(πx), cos(πx), x², \|x\|, √\|x\|, x³, tanh(3x), dead zone ±0.2, limiter ±0.5, diode (x > 0), exp(x)/e. |
| Comparator (C) | 4 | y = a if c ≥ 0, else b. The control c is the weighted sum of the bottom jacks. For limits, bounces and switching between equations. |
| Reference (R) | as needed | +1 or −1 MU. A constant is a reference through a potentiometer. |
| Analog input (A) | 9 | The board's inputs A0 … A8. In SIM: a value set with the mouse wheel. |
| Signal generator (G) | 4 | y = A·wave(2π·f·t): sine, ramp or square; f up to 50 kHz, A from 0 to 1. The phase starts at 0 in IC; HOLD stops it. |
| Switch (SW0, SW1) | 2 | The board's slide switches: +1 when on, otherwise the off value (0 or −1). Section 9.7. |
| Button (BTN0 … BTN3) | 4 | The board's push buttons: +1 while pressed, otherwise the off value (0 or −1). |
| RGB LED (LD4, LD5) | 2 | The board's RGB LEDs: inputs r, g, b from dark (0 and below) to full (+1). No output. |

An open input jack is 0.

## 5. The patch editor

![Lorenz attractor: the patch, and X against Z on the scope in XY mode](images/lorenz.png)

### 5.1 Placing and connecting

- **Place:** click an element in the palette, then click on the panel. Hold
  Shift to keep placing; Esc stops. A new element gets the lowest free number of
  its kind (A0, then A1 …).
- **Number:** right click on an element → **Number** gives it another free
  number of its kind, for example the analog input A5 without placing A0 … A4
  first, or LD5 instead of LD4. Its cords, settings and scope channel stay with
  it; on the rack it moves to the new number's place. Numbers other elements
  have are greyed (summers and potentiometers list only the free ones); the
  accelerometer's axes are chosen the same way, under **Axis**.
- **Connect:** drag from an output (the dot on the right of a symbol) to an
  input jack, or the other way round. A jack takes one cord; an output can feed
  any number.
- **Move a cord:** drag it out of its input jack to another jack, or drop it
  anywhere to remove it.
- **Potentiometer into a cord:** drop a potentiometer onto a cord, and it is
  placed into it.
- **Route:** cords run at right angles. Drag any segment sideways; the corners
  follow. Right click on the cord → **Automatic route** undoes it.
- **Rotate:** R turns the selected symbol 90° clockwise, Shift+R
  counter-clockwise.
- **Delete:** Del, or right click → Delete. **Ctrl+Z** and **Ctrl+Y** undo and
  redo every change, in both views.
- **Zoom:** Ctrl + mouse wheel, or the View menu.

### 5.2 Settings

| What | How |
|---|---|
| Potentiometer | Mouse wheel ±0.01, Shift + wheel ±0.001 (of full scale), double click to type the value. Right click → Parameter. |
| Input weight | Right click on the cord or the input jack → Weight 1 or Weight 10. |
| Integrator time scale | Right click → Time scale k0. |
| Function | Right click on a function generator → Function. |
| Reference | Double click, or right click → +1 / −1. |
| Signal generator | Mouse wheel: frequency ±1 % (Shift ±0.1 %); double click to type it ("440", "2.5k"). Right click: waveform, frequency, amplitude. |
| Analog input (SIM) | Mouse wheel or double click: its value in SIM. |
| Switch | Click: on or off (SIM). Right click → Off value 0 or −1. |
| Button | Pressed while the mouse holds it (SIM). Right click → Off value 0 or −1. |

Every change is **live**: the running machine takes it in the next frame.

### 5.3 Scope channels

The scope has four channels, A (yellow), B (blue), C (pink) and D (green).
Select an element and press **1** to **4**, or right click → Scope channel.
The cord takes the channel's colour.

### 5.4 Named parameters

A potentiometer usually stands for something in the problem: the stiffness
of a spring, a damping, a starting height. Right click on it → **Parameter…**
gives it:

- a **name**, such as *k spring*, shown below the symbol and on the rack;
- a **unit**, such as N/m;
- a **maximum**, and optionally a **minimum**, in the parameter's units.

With a maximum, the potentiometer works at **full scale**: its dial covers
0 … maximum, and the setting is a = value / maximum. A spring of 39.48 N/m on
a potentiometer with maximum 100 N/m sets a = 0.3948. The minimum only stops
the dial (and typed values) from going lower; it does not shift the scale.

From then on the potentiometer shows its value in its own units: in the
symbol, on the rack's dial, on the voltmeter when it is on the potentiometer,
and in the tooltip, which also gives a and the range. Double click types a
value in the parameter's units; one outside the range is kept at its end.
The equations list every named parameter with its value and its setting.

Leave the maximum empty to take the range away: the potentiometer shows a
again. The machine itself only ever sees a, so a patch runs exactly the same
with or without parameters.

## 6. The front panel

The front panel above both views holds:

- **MODE:** the keys IC, OP, HOLD, REP and SINGLE, lit in their colours.
- **RUN TIMES:** the IC and OP times of REP and SINGLE.
- **TIME SCALE:** the global factor on all integrators (click, Shift+click or
  right click to turn back, or the mouse wheel).
- **OP · OVERLOAD:** the OP lamp, the overload lamp and **halt**.
- **SCOPE:** Time or XY display, and which channels are X and Y.
- **SWEEP:** the sweep length: a fixed time, or "= OP" (the default) for one
  sweep per run.
- **DVM:** a six-digit nixie voltmeter. It shows whatever the mouse points at,
  otherwise the selected element. On a potentiometer with a named parameter
  it shows the parameter's value, its name and unit above the tubes.
- **VIEW:** PATCH (F9) and RACK (F10).

### 6.1 The scope

In REP and SINGLE each run is one sweep; older runs fade out like the trace on
a persistent screen. In manual OP the sweeps run one after another: after the
first one, a sweep starts when channel A rises through zero; with channel A
off, or no zero crossing within a sweep, the sweep runs free. The top line
shows the time per division, the sweep length and the trigger.

**File → Export scope as CSV** writes the newest sweep as a table (time in
seconds, then one column per channel in MU); **Export scope as PNG** saves the
screen as a picture.

## 7. Scaling, peaks and equations

**View → Peak values** shows the largest value of each element in the run
beside its symbol.

The **Scaling** tab does the work of rescaling. For every integrator, summer
or multiplier that overloads or stays near zero, it names a factor c that
brings its peak to about 0.8 MU, and lists the cords to change: the cords into
the element ×c, the cords it feeds ×1/c, as new potentiometer settings or
weights. Select an entry, and these cords are highlighted on the panel.

![An overloaded integrator: the Scaling tab says how to fix it](images/scaling.png)

The **Equations** tab writes out the equations of the patch, derived from the
cords: every integrator's derivative with all inversions, weights,
potentiometers and time scales. Use it to check a patch against the problem it
should solve.

![The equations of the damped mass-spring system](images/equations.png)

### 7.1 A worked example: the harmonic oscillator

The problem is ẍ = −ω²·x with ω = 2π/s (1 Hz) and x(0) = 0.8.

1. **Scale.** x stays within ±0.8, but ẋ reaches ω·0.8 ≈ 5. So the machine
   computes v = ẋ/10 instead, which stays within ±0.5.
2. **Integrate twice.** Both integrators have k0 = 10. I1 gets x through the
   potentiometer P1 and gives −10·∫ P1·x dt. I2 gets I1's output and gives
   −10·∫ I1 dt. The inverter S1 turns I2's output back into x, which closes
   the loop through P1.
3. **Set the coefficient.** Since ẍ = −ω²x, the velocity is ẋ = −ω²·∫x dt,
   so I1 gives v = ẋ/10 when 10·P1 = ω²/10, that is P1 = ω²/100 = 0.395.
   Then I2 gives −10·∫ v dt = −x, and S1 gives x.
4. **Initial condition.** I2's IC jack gets x(0): reference R1 through
   P2 = 0.8. As the integrator inverts, its output starts at −0.8 = −x(0),
   and S1 at +0.8.

Open **Examples → Harmonic oscillator** and compare: the Notes tab and the
Equations tab show exactly this.

## 8. The rack

![The rack view of the damped mass-spring system](images/rack.png)

The rack is the same patch as a machine of modules with banana jacks and
cables. A change in the rack is a change in the patch editor and the other
way round, with one undo history. The rack is saved with the patch.

### 8.1 Building the rack

The rack has rows of 24 units, like the rails of a 19-inch rack. The **top
row is fixed**: the scope's four channel jacks (on the board the outputs
IO0 … IO3), the analog inputs A0 … A8 and the board's own switches, buttons
and RGB LEDs (the field **ARTY Z7**, section 9.7). Below it are the patch's rows,
and always one empty row to place into.

The drawer on the left is the **library**:

| Module | Width (units) |
|---|---|
| Integrator, 4 integrators | 1, 4 |
| Summer, 4 summers | 1, 4 |
| 4 potentiometers, 8 potentiometers (two above each other) | 2, 4 |
| Multiplier, 4 multipliers | 1, 4 |
| Function generator, comparator, signal generator | 1 each |
| 4 references | 4 |

- **Place:** click a module in the library, then click on a row. It takes the
  lowest numbers that are on no module yet (a second "4 integrators" holds
  I5 … I8). Shift keeps placing; Esc stops. Each entry shows how many of
  the machine's elements are left for new modules.
- **Move:** drag a module by its plate (the coloured title strip).
- **Remove:** right click on the plate → Remove module. A module whose
  elements are in use is removed together with them and their cables, after
  asking; Undo brings it all back.

The rack never limits the patch: placing a symbol in the patch editor whose
element is on no module adds a module for it. A patch saved without a rack
(an older file, the examples) gets a compact rack made for it. **File →
New** starts from the rack of the patch that was open, with nothing in use.

### 8.2 Patching on the rack

- **Jacks:** red collars are outputs (three bused jacks per module, two for a
  potentiometer; more cables stack on them), black inputs, yellow IC, and the
  scope's four channels in their trace colours.
- **Plug a cable:** drag from a jack to another one. Drag a cable out of its
  input to move it, or double click it to pull it.
- **Weight:** click the tag beside a weighted input: 1 or 10.
- **Potentiometers:** ten-turn dials with counters; the mouse wheel turns them.
  A named parameter's counter shows its value (section 5.4).
- **References:** click the switch for +1 or −1.
- **Switches and buttons** of the ARTY Z7 field: click a switch's lever to
  flip it, hold a button's cap to press it (in SIM). An LED glows in the
  colour of its inputs.
- **Voltmeter:** click a module's name to put it on the voltmeter.
- **Right click** on an element in use gives the same menu as in the patch
  editor.

An element not in use is dimmed. Plugging a cable into it puts it on the
patch, and its symbol appears in the patch editor where there is room.
## 9. The board

### 9.1 Loading FANACOM onto the board

The board needs FANACOM's boot image `BOOT.bin` in its QSPI flash. It holds
the FPGA design and the ARM program, and it is written once, with the AMD
Vitis 2023.2 tools (free of charge):

1. Set **JP4 to JTAG** and connect the board's PROG/UART USB port.
2. In PowerShell, in the unpacked board archive, run
   `.\program_flash.ps1` (give `-Vitis <Vitis folder>\bin` if it does not find
   the tools). It writes and verifies the flash in about 2 to 3 minutes.
3. Set **JP4 to QSPI** and switch the board off and on.

This replaces whatever the flash held before.

After booting, the green LED **LD0** lights: the machine is in IC and waits.
The four green LEDs are the machine's lamps: **LD0 IC, LD1 OP, LD2 HOLD,
LD3 overload**.

### 9.2 Connecting the IDE

Connect the board's PROG/UART USB port to the PC. In the IDE, open
**Machine** and choose **Board on** the board's serial port. The IDE loads the
patch onto the board, and the status line at the top left shows BOARD
instead of SIM. **Machine → SIM** switches back. Both machines always get
every change, so you can switch at any time.

On the board, the scope's REP and SINGLE runs and short sweeps come from the
engine's capture unit, sampled on the engine's own frame clock. In manual OP
with sweeps of 50 ms or more, the board **streams** the four channels
continuously, up to 40,000 samples a second, so the sweeps follow each other
without a gap. The tooltip on the status line shows the samples received and
any lost.

If the IDE cannot connect, check that the board has booted FANACOM (LD0 lit)
and that no other program uses its serial port.

### 9.3 Analog inputs

The analog input elements A0 … A8 read the board's analog pins:

| Element | Pins | Range |
|---|---|---|
| A0 … A5 | shield pins A0 … A5 | 0 V = −1 MU, 1.65 V = 0, 3.3 V = +1 MU |
| A6, A7, A8 | the differential pairs A6/A7, A8/A9, A10/A11 | 0 … 1 V between the two pins |

Each input is converted about 62,000 times a second. Do not apply more than
3.3 V or less than 0 V to the pins.

### 9.4 Analog outputs

The four scope channels A … D are also voltages on the shield pins
**IO0 … IO3**. Each pin is a fast pulse stream (sigma-delta at 25 MHz)
whose average is the value:

| Value | Voltage after the filter |
|---|---|
| −1.25 MU | 0 V |
| −1 MU | 0.33 V |
| 0 MU | 1.65 V |
| +1 MU | 2.97 V |
| +1.25 MU | 3.3 V |

Put an RC low-pass at each pin: **1 kΩ in series and 10 nF to ground**
(corner at 16 kHz); for a cleaner trace add a second stage of 10 kΩ and 1 nF.
Connect the oscilloscope at the capacitor, its ground at the board's GND.
For a phase portrait, set the oscilloscope to XY with channels A and B, and
the IDE's scope channels accordingly. A channel that is off stays at 1.65 V.

### 9.5 Comparator pins

The shield pins **IO4 … IO7** show the comparators C1 … C4: high (3.3 V) when
the comparator's control c was ≥ 0, low otherwise. Use them to trigger the
oscilloscope or to drive external logic.

### 9.6 Running without a PC

**Machine → Store this patch on the board** stores the current patch in the
board's flash, as it runs now: in REP, as a single run, or in OP or IC, with
its potentiometers, scope channels (the outputs IO0 … IO3) and time scale. At
every power-up the board loads it and starts it, with no PC connected.

**Machine → Clear the board's startup patch** removes it; the board then waits
in IC with nothing loaded.

### 9.7 Switches, buttons and LEDs

The board's slide switches **SW0, SW1**, push buttons **BTN0 … BTN3** and RGB
LEDs **LD4, LD5** are elements of the patch, in the palette and in the rack's
ARTY Z7 field.

- A **switch** is +1 MU when on, a **button** +1 MU while pressed. Otherwise
  they give their **off value**: 0 makes them a step into a sum (a load
  switched on, a force applied); −1 makes them a control for a comparator's
  c, which is ≥ 0 only while the switch is on.
- An **RGB LED** has three inputs, r, g and b. Each colour is dark at 0 MU and
  below and shines more as its input goes up to +1 MU. Plug a variable into
  them to see it without a scope: the example *Switch, lag and LED* fades LD4
  from red to green as a first-order lag follows the switch.

In **SIM** a click flips a switch (one undo step), a button is pressed while
the mouse holds it, and the LED symbols glow in the colour of their inputs.
On the **board** the switches and buttons themselves decide: they are read on
the board (debounced, 10 ms) and go into the machine without the PC, so they
also work in a patch stored on the board (section 9.6); a click on them in the
IDE only says so. The LEDs shine on the board at a quarter of their full
current (the Arty's RGB LEDs are glaring), and the symbols show the same.
A board image from before FANACOM 1.2 has no board support: the IDE then
sends the switches' and buttons' values from the PC, as in SIM, and the LEDs
stay dark.

### 9.8 The MAX1000 entry board

The MAX1000 runs FANACOM without a processor: its FPGA holds a serial engine
that works through the patch one element after the other, with the same
numbers as the Arty (bit for bit) and the same serial protocol. SIM computes
as either machine: **Machine → SIM as MAX1000** shows the small machine
without a board.

| Element | Arty Z7-20 | MAX1000 |
|---|---|---|
| Integrators | 16 | 8 |
| Summers | 32 | 16 |
| Potentiometers | 64 | 32 |
| Multipliers, function generators, comparators | 8, 4, 4 | 2, 2, 2 |
| Signal generators | 4 | 2 |
| Analog inputs | A0 … A8 | A0 … A7 |
| Frame | 1 or 2 µs | 2, 5 or 10 µs |
| Capture | 4,096 samples a channel | 1,024 samples a channel |
| Board's own | SW0, SW1, BTN0 … BTN3, LD4, LD5 | the button USER, LED0 … LED7, the accelerometer AX, AY, AZ |
| Stream, startup patch | yes | no |

**Loading.** The board's configuration is `fanacom_max1000.pof` (or
`fanacom_max1000.sof`) from the release. In the Quartus Prime Programmer,
choose the board's USB-Blaster, mode JTAG, and either

- the `.sof` file: FANACOM runs at once, until the board is switched off or
  its reset button is pressed (the flash keeps what it held), or
- the `.pof` file, ticking **Program/Configure** for CFM and UFM: FANACOM is
  then in the configuration flash and starts at every power-up. This replaces
  whatever the flash held before.

**Connecting.** **Machine → Board on** the MAX1000's serial port, as for the
Arty. The IDE reads from the board which one it is: the status line shows
BOARD MAX1000, and the palette, the rack and the frames switch to the small
machine. A patch that is too big for it shows what is missing in the status
line. Every example fits except *Switch, lag and LED*, which needs the Arty's
switch; *MAX1000: tilt the board* in turn needs the MAX1000's accelerometer,
and SIM switches to the MAX1000 when it is opened without a board.

**Pins** (3.3 V logic; header J1 and J2 are the two long MKR rows, J3 the
small USER I/O header, numbered as in figures 11 and 12 of the MAX1000 User Guide):

| Pins | Use |
|---|---|
| J1 pins 2 … 8 (AIN0 … AIN6) | analog inputs A0 … A6: 0 V = −1 MU, 1.65 V = 0, 3.3 V = +1 MU, each converted about 30,000 times a second |
| J3 pin 3 (AIN7) | analog input A7, the same; J3 pin 1 (AIN) and J1 pin 1 (AREF) are not used |
| J2 pins 3 … 6 (D8 … D11) | scope channels A … D, sigma-delta at 25 MHz: an RC low-pass at each, as in section 9.4 |
| J2 pins 7, 8 (D12, D13) | comparators C1, C2: high when the comparator's control c was ≥ 0 |

**Button and LEDs.** The button **USER**, the one beside the eight LEDs, is
the patch's button BTN0 (a patch with BTN0 works on both boards). The button
on the opposite side is the board's reset: it reloads the configuration flash,
so a FANACOM loaded from a `.sof` file is gone. The LEDs **LED0 … LED7** are elements of
their own, in the palette as *LED* and in the rack's MAX1000 field: one input
each, dark at 0 MU and below, full at +1 MU. While the patch leaves them free,
LED0 … LED3 are the machine's lamps: **IC, OP, HOLD and overload**.

**Accelerometer.** The MAX1000 carries a 3-axis accelerometer, an ST LIS3DH.
Its axes are the elements **AX, AY and AZ** (in the palette as *Acceleration*,
in the rack's ACCELEROMETER field): sources like the analog inputs, each with a
new reading 1,344 times a second at 12 bits. The chip's full scale is ±1 MU:
±2 g by default, so 1 g is 0.5 MU and a board lying flat gives AZ ≈ +0.5.
An axis reads +1 g when it points up: **+X** points across the board towards
the edge with the eight LEDs, **+Y** along it towards the USB connector, and
**+Z** out of the side with the components.
Right click on an axis → **Full scale** chooses ±2, 4, 8 or 16 g; it is one
setting for all three axes and is saved with the patch. The equations show
each axis with its scale, for example `AX = a_x / 2 g`. The chip's zero is
not exact (a few hundredths of a g) and its readings vary by about 5 … 13 mg
(RMS) at rest; a patch that needs an exact zero subtracts it with a
potentiometer on a reference, and one that needs a quieter value smooths it
with an integrator (a first-order lag). In SIM, and with a MAX1000
configuration older than release 1.4.0 (logic version 1.1), an axis is a value
set like an input's: the mouse wheel or a double click, −1 … +1.

![The example "MAX1000: tilt the board" in the rack: the ACCELEROMETER field beside the MAX1000's own](images/tilt-rack.png)

## 10. Files and examples

Patches are saved as readable text files (`.acpatch`, JSON) with **File →
Save** and opened with **File → Open**. A patch file holds the elements,
cords and their routes, potentiometer settings and parameters, the rack,
scope channels, run times and mode, and the notes.

The **Examples** menu has:

| Example | Shows |
|---|---|
| Harmonic oscillator | Two integrators in a loop; section 7.1. |
| Damped mass-spring system | Named parameters (k in N/m, d in N·s/m); a damper to turn while it runs. |
| Pendulum | Large swings with sin from a function generator. |
| Van der Pol oscillator | A limit cycle, with a multiplier. |
| Duffing oscillator | A forced, chaotic oscillator with a signal generator. |
| Lorenz attractor | The butterfly in XY; three integrators, two multipliers. |
| Rössler attractor | Another chaotic attractor. |
| Predator and prey | Lotka-Volterra population cycles. |
| Bouncing ball | A comparator reverses the speed at the floor. |
| Heat conduction in a rod | A partial differential equation by the method of lines. |
| Low-pass filter | A signal generator through a first-order filter. |
| Switch, lag and LED | The board's switch, a first-order lag, and an RGB LED that shows it (section 9.7). |
| MAX1000: tilt the board | A ball rolls on a plane between two walls; the plane is the MAX1000, its slope the accelerometer's AX (section 9.8). |

![Bouncing ball: the comparator reverses the speed at the floor](images/bouncing-ball.png)

## 11. Keys

| Key | Action |
|---|---|
| F1 | This manual |
| F2 | Help on the selected element |
| F5 / F6 / F7 / F8 | OP / REP / HOLD / IC |
| F9 / F10 | Patch editor / rack |
| 1 … 4 | Put the selected element on scope channel A … D |
| R / Shift+R | Rotate the selected symbol right / left |
| Del | Delete the selection |
| Esc | Stop placing |
| Ctrl+N / Ctrl+O / Ctrl+S | New / open / save |
| Ctrl+Z / Ctrl+Y | Undo / redo |
| Ctrl + mouse wheel | Zoom |
| Mouse wheel / Shift + wheel | Turn a potentiometer or a generator coarse / fine |

**Help → How to patch** has a short summary of the editing.

## 12. Technical data

| Property | Value |
|---|---|
| Board | Digilent Arty Z7-20 (Zynq-7020); the MAX1000 in section 9.8 |
| Engine clock | 200 MHz (MAX1000: 100 MHz) |
| Frame | 1 µs (1 MHz), 2 µs for very large patches, exact to the crystal |
| Integration | semi-implicit (symplectic) Euler; an undamped 1 Hz oscillator keeps its amplitude within 0.24 ppm over 100 s |
| Values | 32-bit fixed point Q2.30: resolution 9.3·10⁻¹⁰ MU, limited at ±1.25 MU |
| Coefficients | Q5.20: 0 … 10, resolution 9.5·10⁻⁷ |
| Integrator states | 48 bit, Q2.46 |
| Function tables | 1025 points, linear interpolation |
| Signal generators | 48-bit phase, frequency steps of 3.6·10⁻⁹ Hz, up to 50 kHz |
| Capture | 4 channels × 4096 samples, full 32-bit values |
| Stream | 4 channels × 16 bit, up to 40,000 samples a second, continuous |
| Analog inputs | 9, 12 bit, about 62 kS/s each |
| Analog outputs | 4, sigma-delta at 25 MHz, 0 … 3.3 V for ±1.25 MU |
| Link | USB serial, 4,000,000 baud |
| Startup patch | in the QSPI flash, up to 1 MB, CRC-checked |

## 13. Building from source

The source is at github.com/andiepp/FANACOM. The README describes how to
build the IDE (.NET 10 SDK), the FPGA design (AMD Vivado 2023.2), the ARM
program and boot image (AMD Vitis 2023.2), and how to check the board against
the model.

---

FANACOM is an original design. Its look follows the general style of
classic analog computers; no manufacturer's names, marks or panel layouts are
copied.
