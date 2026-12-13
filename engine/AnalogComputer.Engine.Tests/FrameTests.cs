using AnalogComputer.Engine;

namespace AnalogComputer.Engine.Tests;

/// <summary>The frame per patch (design D8): 1 µs when the engine's clocks fit, else 2 µs.</summary>
public class FrameTests
{
    /// <summary>A ramp integrator, and optionally a chain of summers long enough to need the 2 µs frame.</summary>
    private static Patch Ramp(int chain)
    {
        var p = new Patch();
        p.Reference("+1", 1);
        p.Integrator("I1").In("+1");                     // y = -t
        for (int k = 1; k <= chain; k++)
            p.Summer($"S{k}").In(k == 1 ? "+1" : $"S{k - 1}");
        return p;
    }

    [Fact]
    public void ExamplesGetTheShortFrame()
    {
        foreach (var patch in new[] { Examples.Oscillator(1, 0.8), Examples.VanDerPol(), Examples.Lorenz() })
        {
            var t = Translator.BuildForMachine(patch);
            Assert.Equal(1e-6, t.Formats.FrameSeconds);
            Assert.InRange(HardwareImage.FrameClocks(t), 1, HardwareImage.PeriodClocks(t));
        }
    }

    [Fact]
    public void ALongChainGetsTheLongFrame()
    {
        var t = Translator.BuildForMachine(Ramp(24));    // 24 summers in series: about 24 x 11 clocks
        Assert.Equal(2e-6, t.Formats.FrameSeconds);
        Assert.Equal(400, HardwareImage.PeriodClocks(t));
        Assert.InRange(HardwareImage.FrameClocks(t), 201, 400);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(24)]
    public void MachineTimeIsTheSameOnBothFrames(int chain)
    {
        var t = Translator.BuildForMachine(Ramp(chain));
        var e = new Engine(t);
        e.SetMode(Mode.OP);
        e.Step((long)Math.Round(0.1 * t.Formats.FrameRate));
        Assert.Equal(-0.1, e.Read("I1"), 1e-6);
        Assert.Equal(0.1, e.RunTime, 1e-9);
    }

    [Fact]
    public void TheEngineSwitchesFramesWithANewTable()
    {
        var shortFrame = Translator.BuildForMachine(Ramp(0));
        var longFrame = Translator.BuildForMachine(Ramp(24));
        var e = new Engine(shortFrame);
        e.SetMode(Mode.OP);
        e.Step(50_000);                                  // 50 ms on the 1 µs frame
        e.Load(longFrame);
        e.Step(25_000);                                  // 50 ms on the 2 µs frame
        Assert.Equal(-0.1, e.Read("I1"), 1e-6);          // the integrator carried over
    }

    [Fact]
    public void ThePeriodFollowsTheFrame()
    {
        Assert.Equal(200, HardwareImage.PeriodClocks(Translator.BuildForMachine(Ramp(0))));
        Assert.Equal(400, HardwareImage.PeriodClocks(Translator.BuildForMachine(Ramp(24))));
    }
}
