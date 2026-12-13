# Phase 1 measurements (generated)

Generated 2026-12-12 22:35 by tools/Measure. Machine units (MU); ppm = 10⁻⁶.

## 1. Integration method and frame rate (D6), default formats

Undamped oscillators, x0 = 0.8: amplitude = largest |x| in the last period, against x0. Frequency error
against the ideal potentiometer setting (all errors) and against the rounded coefficient (the method alone).

| Oscillator | ω·h at 1 MHz | Run | Method | Frame | Amplitude error | Frequency error | Frequency error, method alone |
|---|---|---|---|---|---|---|---|
| 1 Hz | 6.3e-6 | 100 s | Euler | 1 µs | +1976.095 ppm | -0.256 ppm | 0.000 ppm |
| 1 Hz | 6.3e-6 | 100 s | SemiImplicit | 1 µs | +0.238 ppm | -0.256 ppm | 0.000 ppm |
| 1 Hz | 6.3e-6 | 100 s | Heun | 1 µs | +0.241 ppm | -0.256 ppm | 0.000 ppm |
| 1 Hz | 6.3e-6 | 100 s | Euler | 2 µs | +3955.869 ppm | -0.256 ppm | 0.000 ppm |
| 1 Hz | 6.3e-6 | 100 s | SemiImplicit | 2 µs | +0.238 ppm | -0.256 ppm | 0.000 ppm |
| 1 Hz | 6.3e-6 | 100 s | Heun | 2 µs | +0.240 ppm | -0.256 ppm | 0.000 ppm |
| 100 Hz | 6.3e-4 | 10 s | Euler | 1 µs | +562500.000 ppm | -7.434 ppm | -7.178 ppm |
| 100 Hz | 6.3e-4 | 10 s | SemiImplicit | 1 µs | +0.287 ppm | -0.240 ppm | +0.016 ppm |
| 100 Hz | 6.3e-4 | 10 s | Heun | 1 µs | +0.432 ppm | -0.190 ppm | +0.066 ppm |
| 100 Hz | 6.3e-4 | 10 s | Euler | 2 µs | +562500.000 ppm | -23.427 ppm | -23.171 ppm |
| 100 Hz | 6.3e-4 | 10 s | SemiImplicit | 2 µs | +0.276 ppm | -0.190 ppm | +0.066 ppm |
| 100 Hz | 6.3e-4 | 10 s | Heun | 2 µs | +1.796 ppm | +0.007 ppm | +0.263 ppm |
| 1.59 kHz (ω = 10⁴/s) | 1.0e-2 | 0.1 s | Euler | 1 µs | +562500.000 ppm | -368.921 ppm | -368.921 ppm |
| 1.59 kHz (ω = 10⁴/s) | 1.0e-2 | 0.1 s | SemiImplicit | 1 µs | +9.096 ppm | +0.742 ppm | +0.742 ppm |
| 1.59 kHz (ω = 10⁴/s) | 1.0e-2 | 0.1 s | Heun | 1 µs | +125.104 ppm | +16.666 ppm | +16.666 ppm |
| 1.59 kHz (ω = 10⁴/s) | 1.0e-2 | 0.1 s | Euler | 2 µs | +562500.000 ppm | -1075.554 ppm | -1075.554 ppm |
| 1.59 kHz (ω = 10⁴/s) | 1.0e-2 | 0.1 s | SemiImplicit | 2 µs | +50.223 ppm | +9.731 ppm | +9.731 ppm |
| 1.59 kHz (ω = 10⁴/s) | 1.0e-2 | 0.1 s | Heun | 2 µs | +999.692 ppm | +66.659 ppm | +66.659 ppm |

Damped oscillator (1 Hz, ζ = 0.1, x0 = 0.8) against the exact solution over 10 s: largest |error|.

| Method | Frame | Largest error |
|---|---|---|
| Euler | 1 µs | 9.1e-6 MU |
| SemiImplicit | 1 µs | 2.2e-6 MU |
| Heun | 1 µs | 7.9e-7 MU |
| Euler | 2 µs | 1.8e-5 MU |
| SemiImplicit | 2 µs | 4.1e-6 MU |
| Heun | 2 µs | 7.9e-7 MU |

Van der Pol (μ = 1, period about 1.06 s) against the RK4 reference: limit cycle between 10 s and 20 s.

| Method | Frame | Period error | Amplitude error | Overloads |
|---|---|---|---|---|
| Euler | 1 µs | +4.924 ppm | +6.201 ppm | none |
| SemiImplicit | 1 µs | -3.206 ppm | -1.749 ppm | none |
| Heun | 1 µs | +0.329 ppm | +0.247 ppm | none |
| Euler | 2 µs | +9.519 ppm | +12.155 ppm | none |
| SemiImplicit | 2 µs | -6.741 ppm | -3.747 ppm | none |
| Heun | 2 µs | +0.329 ppm | +0.248 ppm | none |
Reference: period 1.060495 s, amplitude 0.803448 MU.

Lorenz (chaotic): time until X differs from the RK4 reference by more than 0.01 MU. Two references
(RK4 with 10 µs and 5 µs steps) show how long any computation can agree at all.

| Method | Frame | Agrees until | Peak X, Y, Z | Overloads |
|---|---|---|---|---|
| RK4 5 µs (reference 2) | — | 30.00 s | | |
| Euler | 1 µs | 14.17 s | 0.78, 0.91, 0.96 | none |
| SemiImplicit | 1 µs | 18.26 s | 0.78, 0.91, 0.96 | none |
| Heun | 1 µs | 21.43 s | 0.78, 0.91, 0.96 | none |
| Euler | 2 µs | 13.94 s | 0.78, 0.91, 0.96 | none |
| SemiImplicit | 2 µs | 16.82 s | 0.78, 0.91, 0.96 | none |
| Heun | 2 µs | 21.43 s | 0.78, 0.91, 0.96 | none |

## 2. Number formats (D2), 1 MHz

1 Hz oscillator over 100 s and damped oscillator over 10 s, for the two candidate methods.

| Formats | Method | Amplitude error | Frequency error | Damped: largest error |
|---|---|---|---|---|
| V30 C20 S46 (proposal) | SemiImplicit | +0.238 ppm | -0.256 ppm | 2.2e-6 MU |
| V30 C20 S46 (proposal) | Heun | +0.241 ppm | -0.256 ppm | 7.9e-7 MU |
| V30 C16 S46 | SemiImplicit | +3.815 ppm | +8.199 ppm | 3.4e-5 MU |
| V30 C16 S46 | Heun | +3.817 ppm | +8.199 ppm | 3.4e-5 MU |
| V30 C24 S46 | SemiImplicit | +0.015 ppm | -0.030 ppm | 1.9e-6 MU |
| V30 C24 S46 | Heun | +0.017 ppm | -0.030 ppm | 9.0e-8 MU |
| V30 C20 S40 | SemiImplicit | +0.238 ppm | -0.259 ppm | 2.2e-6 MU |
| V30 C20 S40 | Heun | +0.378 ppm | -0.259 ppm | 8.6e-7 MU |
| V30 C20 S38 | SemiImplicit | +0.231 ppm | -0.259 ppm | 2.2e-6 MU |
| V30 C20 S38 | Heun | +0.919 ppm | -0.259 ppm | 1.1e-6 MU |
| V30 C20 S54 | SemiImplicit | +0.238 ppm | -0.256 ppm | 2.2e-6 MU |
| V30 C20 S54 | Heun | +0.238 ppm | -0.256 ppm | 7.9e-7 MU |
| V24 C20 S40 | SemiImplicit | +0.238 ppm | -0.256 ppm | 2.2e-6 MU |
| V24 C20 S40 | Heun | +0.387 ppm | -0.256 ppm | 8.8e-7 MU |

V = value fraction bits (Q2.V), C = coefficient fraction bits (Q5.C), S = integrator state fraction bits (Q2.S).

Small inputs: a constant analog input into an integrator with time scale 1 for 1 s, error of the result.
The state increment per frame is input x h in state LSB; it is rounded every frame.

| State format | 1e-2 MU | 1e-3 MU | 1e-4 MU | 1e-5 MU | 1e-6 MU | 1e-7 MU |
|---|---|---|---|---|---|---|
| Q2.38 (40 bits) | +0.0080 % | +0.0444 % | -1.7742 % | +9.1459 % | -100.0000 % | -100.0000 % |
| Q2.40 (42 bits) | -0.0011 % | +0.0444 % | +0.0447 % | +0.0466 % | -9.0317 % | -100.0000 % |
| Q2.46 (48 bits) (proposal) | -0.0001 % | +0.0004 % | +0.0019 % | +0.0466 % | -0.5587 % | 0.0000 % |
| Q2.54 (56 bits) | 0.0000 % | 0.0000 % | 0.0000 % | 0.0000 % | 0.0000 % | 0.0000 % |

## 3. Capacity and simulator speed

Every element of the proposal with all inputs used: 260 input terms per frame, plus 4 DAC outputs
= 264. One MAC lane at 200 MHz has room for 200 per 1 µs frame, two lanes for 400.

| Example | Elements in the table | Input terms | Clocks (2 lanes) | C# simulator, Semi-implicit | C# simulator, Heun |
|---|---|---|---|---|---|
| Oscillator | 3 | 5 | 3 | 27.67 | 13.67 |
| Van der Pol | 6 | 11 | 6 | 14.77 | 6.13 |
| Lorenz | 8 | 17 | 9 | 9.86 | 4.88 |

Simulator speed as a multiple of real time at 1 MHz (1.00 = 1 million frames per second), one core of the PC.
