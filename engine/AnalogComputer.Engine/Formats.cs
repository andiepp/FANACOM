namespace AnalogComputer.Engine;

/// <summary>
/// The fixed-point formats and the frame period of the engine. The FPGA uses the same
/// formats, so the model is bit-exact with it (design 4.4).
/// </summary>
/// <param name="ValueFrac">Fraction bits of a value slot; 1 machine unit = 2^ValueFrac (Q2.30: 30).</param>
/// <param name="CoefFrac">Fraction bits of a coefficient (potentiometer x weight; Q5.20: 20).</param>
/// <param name="StateFrac">Fraction bits of an integrator state (Q2.46 in 48 bits: 46).</param>
/// <param name="FrameSeconds">The frame period h, 1 µs at 1 MHz.</param>
public sealed record Formats(int ValueFrac = 30, int CoefFrac = 20, int StateFrac = 46, double FrameSeconds = 1e-6)
{
    /// <summary>The proposal of the design draft: Q2.30 values, Q5.20 coefficients, Q2.46 states, 1 MHz.</summary>
    public static Formats Default { get; } = new();

    /// <summary>Extra fraction bits of the integrator gain constant G = k0 · h.</summary>
    public const int GainShift = 34;

    /// <summary>Signal generator phase: 48 bits for one period, so the frequency step is 3.6 nHz at 1 MHz.</summary>
    public const int PhaseBits = 48;

    /// <summary>1 machine unit as a value.</summary>
    public long One => 1L << ValueFrac;

    /// <summary>The limit of every output, ±1.25 machine units (the amplifier's rails).</summary>
    public long Limit => One + (One >> 2);

    /// <summary>1 machine unit as an integrator state.</summary>
    public long StateOne => 1L << StateFrac;

    /// <summary>The integrator state's limit, ±1.25 machine units.</summary>
    public long StateLimit => StateOne + (StateOne >> 2);

    public double FrameRate => 1.0 / FrameSeconds;

    public long ToValue(double mu) => (long)Math.Round(mu * One, MidpointRounding.AwayFromZero);

    public double ToMachineUnits(long value) => value / (double)One;

    /// <summary>A coefficient (potentiometer setting times input weight) as the engine holds it.</summary>
    public long ToCoefficient(double c)
    {
        long q = (long)Math.Round(c * (1L << CoefFrac), MidpointRounding.AwayFromZero);
        if (Math.Abs(q) >= 16L << CoefFrac)
            throw new PatchException($"coefficient {c} is outside ±16");
        return q;
    }

    /// <summary>The integrator gain constant for time scale k0: k0 · h · 2^(StateFrac - ValueFrac + GainShift).</summary>
    public long IntegratorGain(int timeScale) =>
        (long)Math.Round(timeScale * FrameSeconds * Math.Pow(2, StateFrac - ValueFrac + GainShift), MidpointRounding.AwayFromZero);

    public override string ToString() =>
        $"Q2.{ValueFrac} values, Q5.{CoefFrac} coefficients, Q2.{StateFrac} states, {FrameRate / 1e3:0} kHz";
}

/// <summary>A patch that breaks the machine's rules, or that the engine cannot compute.</summary>
public sealed class PatchException(string message) : Exception(message);
