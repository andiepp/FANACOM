using AnalogComputer.Engine;

namespace AnalogComputer.Engine.Tests;

using Engine = AnalogComputer.Engine.Engine;

/// <summary>The signal generator: a 48-bit phase accumulator advanced every OP frame.</summary>
public class GeneratorTests
{
    private static Engine Run(Waveform w, double hz, double amplitude, long frames)
    {
        var p = new Patch();
        p.Generator("G1", w, hz, amplitude);
        var e = new Engine(Translator.Build(p)).Started();
        e.Step(frames);
        return e;
    }

    [Fact]
    public void SineFollowsTheClock()
    {
        // 1 Hz: a quarter period after 0.25 s, the output is the amplitude
        Assert.Equal(0.5, Run(Waveform.Sine, 1, 0.5, 250_000).Read("G1"), 6);
        Assert.Equal(0.0, Run(Waveform.Sine, 1, 0.5, 500_000).Read("G1"), 5);
        Assert.Equal(-0.5, Run(Waveform.Sine, 1, 0.5, 750_000).Read("G1"), 6);
    }

    [Fact]
    public void RampAndSquare()
    {
        Assert.Equal(-0.5, Run(Waveform.Ramp, 10, 1, 25_000).Read("G1"), 5);     // a quarter period: -1 + 2/4
        Assert.Equal(1.0, Run(Waveform.Square, 10, 1, 25_000).Read("G1"), 9);
        Assert.Equal(-1.0, Run(Waveform.Square, 10, 1, 75_000).Read("G1"), 9);
        Assert.False(Run(Waveform.Square, 10, 1, 75_000).AnyOverload);           // exactly 1 is no overload
    }

    [Fact]
    public void ThePhaseStartsAtZeroInIcAndStopsInHold()
    {
        var p = new Patch();
        p.Generator("G1", Waveform.Sine, 1, 1);
        var e = new Engine(Translator.Build(p));
        e.StartRepetitive(1, 300_000);
        e.Step(1);
        Assert.Equal(0, e.Read("G1"));
        e.Step(250_000);
        double top = e.Read("G1");
        Assert.Equal(1, top, 6);
        e.SetMode(Mode.HOLD);
        e.Step(1000);
        Assert.Equal(top, e.Read("G1"));
        e.StartRepetitive(1, 300_000);
        e.Step(1);
        Assert.Equal(0, e.Read("G1"));
    }

    [Fact]
    public void FrequencyIsExactToTheMicrohertz()
    {
        // after 100 s of a 7.3 Hz sine the phase is still right
        var e = Run(Waveform.Sine, 7.3, 1, 100_000_000);
        Assert.Equal(Math.Sin(2 * Math.PI * 7.3 * 100), e.Read("G1"), 5);
    }

    [Fact]
    public void LowPassFilterMatchesTheReference()
    {
        // y' = 10 (u - y): a square wave through a first-order lag, against RK4
        var p = new Patch();
        p.Generator("G1", Waveform.Square, 2, 0.8);
        p.Integrator("I1", 10).In("G1").In("I1");       // I1 = -y
        var t = Translator.Build(p);
        var e = new Engine(t).Started();
        var r = new ReferenceSimulator(t);
        double worst = 0;
        for (int ms = 1; ms <= 1000; ms++)
        {
            e.Step(1000);
            r.RunTo(ms / 1000.0, 1e-5);
            worst = Math.Max(worst, Math.Abs(e.Read("I1") - r.Read("I1")));
        }
        Assert.True(worst < 2e-4, $"largest difference {worst}");
    }

    [Fact]
    public void RulesAreChecked()
    {
        var p = new Patch();
        p.Generator("G1", Waveform.Sine, 60_000);
        Assert.Contains("kHz", Assert.Throws<PatchException>(() => Translator.Build(p)).Message);
        p = new Patch();
        p.Generator("G1", Waveform.Sine, 1, 1.5);
        Assert.Contains("amplitude", Assert.Throws<PatchException>(() => Translator.Build(p)).Message);
    }

    [Fact]
    public void NewTableKeepsThePhase()
    {
        var p = new Patch();
        p.Generator("G1", Waveform.Sine, 1, 1);
        var e = new Engine(Translator.Build(p)).Started();
        e.Step(100_000);
        p["G1"].Frequency = 2;                        // turning the frequency: no jump in the output
        e.Load(Translator.Build(p));
        double before = e.Read("G1");
        e.Step(1);
        Assert.Equal(before, e.Read("G1"), 4);
    }
}
