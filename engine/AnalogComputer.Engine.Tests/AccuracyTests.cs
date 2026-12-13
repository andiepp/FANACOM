using AnalogComputer.Engine;

namespace AnalogComputer.Engine.Tests;

/// <summary>The examples against exact solutions and the double-precision reference (short runs; the
/// long measurements are in tools/Measure).</summary>
public class AccuracyTests
{
    [Theory]
    [InlineData(Integration.SemiImplicit)]
    [InlineData(Integration.Heun)]
    public void OscillatorKeepsItsAmplitude(Integration method)
    {
        // 1 Hz for 10 s: amplitude within 0.01 %
        const double x0 = 0.8, w = 2 * Math.PI;
        var e = new Engine(Translator.Build(Examples.Oscillator(1, x0)), method).Started();
        e.Step(10_000_000);
        double x = -e.Read("I2"), v = e.Read("I1");
        double amplitude = Math.Sqrt(x * x + Math.Pow(10 * v / w, 2));
        Assert.InRange(amplitude / x0 - 1, -1e-4, 1e-4);
    }

    [Fact]
    public void DampedOscillatorFollowsTheExactSolution()
    {
        const double x0 = 0.8, zeta = 0.1, w = 2 * Math.PI;
        var e = new Engine(Translator.Build(Examples.Oscillator(1, x0, zeta))).Started();
        double wd = w * Math.Sqrt(1 - zeta * zeta), worst = 0;
        for (int ms = 1; ms <= 3000; ms++)
        {
            e.Step(1000);
            double t = ms / 1000.0;
            double exact = x0 * Math.Exp(-zeta * w * t) * (Math.Cos(wd * t) + zeta / Math.Sqrt(1 - zeta * zeta) * Math.Sin(wd * t));
            worst = Math.Max(worst, Math.Abs(-e.Read("I2") - exact));
        }
        Assert.True(worst < 1e-4, $"largest error {worst}");
    }

    [Fact]
    public void VanDerPolMatchesTheReference()
    {
        var table = Translator.Build(Examples.VanDerPol());
        var e = new Engine(table, Integration.Heun).Started();
        var r = new ReferenceSimulator(table);
        double worst = 0;
        for (int ms = 1; ms <= 2000; ms++)
        {
            e.Step(1000);
            r.RunTo(ms / 1000.0, 1e-4);
            worst = Math.Max(worst, Math.Abs(e.Read("S1") - r.Read("S1")));
        }
        Assert.True(worst < 1e-3, $"largest difference {worst}");
        Assert.Empty(e.OverloadedElements);
    }

    [Fact]
    public void LorenzStaysInsideTheMachineUnits()
    {
        var e = new Engine(Translator.Build(Examples.Lorenz())).Started();
        e.Step(3_000_000);
        Assert.Empty(e.OverloadedElements);
        Assert.InRange(e.Peak("IZ"), 0.5, 1.0);
    }
}
