namespace AnalogComputer.Engine;

/// <summary>
/// Example patches, built by the classic rules: inverting summers and integrators, potentiometers
/// from 0 to 1, input weights 1 and 10, negative signs only through inverters.
/// </summary>
public static class Examples
{
    /// <summary>
    /// A (damped) oscillator: x'' = -k0² w1 w2 a1 · x - k0 a2 · x'.
    /// I1 gives v = x' / (k0 w2), I2 gives -x, S1 gives x. P3 sets x(0) from +1.
    /// ω² = k0² w1 w2 a1, 2ζω = k0 a2.
    /// </summary>
    public static Patch Oscillator(int k0, int w1, int w2, double a1, double a2, double x0)
    {
        var p = new Patch();
        p.Reference("+1", 1);
        p.Potentiometer("P3", x0, "+1");
        p.Integrator("I1", k0).In("P1", w1).In("P2");
        p.Integrator("I2", k0).In("I1", w2).Ic("P3");
        p.Summer("S1").In("I2");
        p.Potentiometer("P1", a1, "S1");
        p.Potentiometer("P2", a2, "I1");
        return p;
    }

    /// <summary>An undamped oscillator of the given frequency (k0 = 10, weights 1), started at x0.</summary>
    public static Patch Oscillator(double hz, double x0, double zeta = 0)
    {
        double w = 2 * Math.PI * hz;
        return Oscillator(10, 1, 1, w * w / 100, 2 * zeta * w / 10, x0);
    }

    /// <summary>
    /// Van der Pol, x_ττ = μ(1 - x²) x_τ - x, with x = 2.5 X and τ = 2π t (a period of about 1 s for μ = 1).
    /// I2 gives -X (X(0) = P4), I1 gives V = X'/10; Σ for I1 = (ω0²/100) X - (ω0 μ/10) V + (ω0 μ s²/10) V X².
    /// </summary>
    public static Patch VanDerPol(double mu = 1, double x0 = 0.4)
    {
        const double s = 2.5;
        double w0 = 2 * Math.PI;
        var p = new Patch();
        p.Reference("+1", 1);
        p.Potentiometer("P4", x0, "+1");
        p.Integrator("I1", 10).In("P1").In("P2").In("P3", 10);
        p.Integrator("I2", 10).In("I1").Ic("P4");
        p.Summer("S1").In("I2");                 // X
        p.Summer("S2").In("I1");                 // -V
        p.Multiplier("M1", "S1", "S1");         // X²
        p.Multiplier("M2", "M1", "I1");         // V X²
        p.Potentiometer("P1", w0 * w0 / 100, "S1");
        p.Potentiometer("P2", w0 * mu / 10, "S2");
        p.Potentiometer("P3", w0 * mu * s * s / 100, "M2");
        return p;
    }

    /// <summary>
    /// The Lorenz system (σ = 10, ρ = 28, β = 8/3) in real seconds, scaled x = 25 X, y = 30 Y, z = 50 Z.
    /// Integrators give -X, -Y, -Z (k0 = 10); S1..S3 invert them.
    /// X' = 10(1.2 Y - X), Y' = 23.33 X - 41.67 X Z - Y, Z' = 15 X Y - 2.667 Z.
    /// </summary>
    public static Patch Lorenz()
    {
        var p = new Patch();
        p.Reference("+1", 1);
        p.Potentiometer("PX0", 1.0 / 25, "+1");
        p.Potentiometer("PY0", 1.0 / 30, "+1");
        p.Potentiometer("PZ0", 1.0 / 50, "+1");
        p.Integrator("IX", 10).In("PXY", 10).In("IX").Ic("PX0");
        p.Integrator("IY", 10).In("PYX", 10).In("PYXZ", 10).In("PYY").Ic("PY0");
        p.Integrator("IZ", 10).In("PZXY", 10).In("PZZ").Ic("PZ0");
        p.Summer("SX").In("IX");                // X
        p.Summer("SY").In("IY");                // Y
        p.Summer("SZ").In("IZ");                // Z
        p.Multiplier("M1", "IX", "SZ");          // -X Z
        p.Multiplier("M2", "SX", "SY");          // X Y
        p.Potentiometer("PXY", 0.12, "SY");      // 1.2 Y (weight 10)
        p.Potentiometer("PYX", 7.0 / 30, "SX");  // 2.333 X (weight 10)
        p.Potentiometer("PYXZ", 1.25 / 3, "M1"); // -4.167 X Z (weight 10)
        p.Potentiometer("PYY", 0.1, "IY");       // -0.1 Y
        p.Potentiometer("PZXY", 0.15, "M2");     // 1.5 X Y (weight 10)
        p.Potentiometer("PZZ", 0.8 / 3, "IZ");   // -0.2667 Z
        return p;
    }
}
