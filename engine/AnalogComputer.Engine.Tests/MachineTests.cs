using AnalogComputer.Engine;

namespace AnalogComputer.Engine.Tests;

/// <summary>The machine's rules, the evaluation order, the modes and live patching.</summary>
public class MachineTests
{
    [Fact]
    public void RulesOfTheMachineAreChecked()
    {
        var p = new Patch();
        p.Reference("+1", 1);
        p.Potentiometer("P1", 1.2, "+1");
        Assert.Contains("0 to 1", Assert.Throws<PatchException>(() => Translator.Build(p)).Message);

        p = new Patch();
        p.Reference("+1", 1);
        p.Summer("S1").In("+1", 5);
        Assert.Contains("weight", Assert.Throws<PatchException>(() => Translator.Build(p)).Message);

        p = new Patch();
        p.Reference("+1", 1);
        p.Integrator("I1", 3).In("+1");
        Assert.Contains("time scale", Assert.Throws<PatchException>(() => Translator.Build(p)).Message);

        p = new Patch { Capacity = Capacity.Default with { Multipliers = 1 } };
        p.Reference("+1", 1);
        p.Multiplier("M1", "+1", "+1");
        p.Multiplier("M2", "+1", "+1");
        Assert.Contains("the machine has 1", Assert.Throws<PatchException>(() => Translator.Build(p)).Message);
    }

    [Fact]
    public void AlgebraicLoopIsReported()
    {
        var p = new Patch();
        p.Reference("+1", 1);
        p.Summer("S1").In("+1").In("P1");
        p.Summer("S2").In("S1");
        p.Potentiometer("P1", 0.5, "S2");
        var ex = Assert.Throws<PatchException>(() => Translator.Build(p));
        Assert.Contains("algebraic loop", ex.Message);
        Assert.Contains("S1", ex.Message);
        Assert.Contains("S2", ex.Message);
    }

    [Fact]
    public void ChainOfSummersSettlesInOneFrame()
    {
        var p = new Patch();
        p.Reference("+1", 1);
        p.Summer("S3").In("S2");      // entered first, evaluated last
        p.Summer("S2").In("S1");
        p.Summer("S1").In("+1");
        var t = Translator.Build(p);
        Assert.Equal(new[] { "S1", "S2", "S3" }, t.Order);
        var e = new Engine(t);
        e.Step();
        Assert.Equal(-1.0, e.Read("S3"), 12);
    }

    [Fact]
    public void IntegratorsFollowTheirInputs()
    {
        var t = Translator.Build(Examples.Oscillator(1, 0.5));
        Assert.Equal(new[] { "I2", "S1", "I1" }, t.Order);
        Assert.Equal(5, t.Terms.Length);       // I2: IC + I1; S1: I2; I1: P1 + P2
    }

    [Fact]
    public void RepetitiveOperationRestartsEveryRun()
    {
        var e = new Engine(Translator.Build(Examples.Oscillator(1, 0.5)));
        e.StartRepetitive(10, 250_000);
        e.Step(10);
        Assert.Equal(Mode.IC, e.Mode);
        Assert.Equal(0.5, -e.Read("I2"), 9);
        e.Step(250_000);                         // a quarter period: x near 0
        Assert.Equal(Mode.OP, e.Mode);
        Assert.InRange(-e.Read("I2"), -1e-4, 1e-4);
        e.Step(10);                              // IC again
        Assert.Equal(Mode.IC, e.Mode);
        Assert.Equal(0.5, -e.Read("I2"), 9);
    }

    [Fact]
    public void HoldFreezesTheIntegrators()
    {
        var e = new Engine(Translator.Build(Examples.Oscillator(1, 0.5))).Started();
        e.Step(100_000);
        Assert.NotEqual(0, e.ReadRaw("I1"));
        double x = e.Read("I2");
        e.SetMode(Mode.HOLD);
        e.Step(1000);
        Assert.Equal(x, e.Read("I2"));
        e.SetMode(Mode.OP);                      // continues the same run
        e.Step(1);
        Assert.Equal(100_001, e.RunFrames);
    }

    [Fact]
    public void TurnedPotentiometerActsInTheNextFrame()
    {
        var p = new Patch();
        p.Reference("+1", 1);
        p.Potentiometer("P1", 0.2, "+1");
        p.Summer("S1").In("P1");
        var t = Translator.Build(p);
        var e = new Engine(t);
        e.Step();
        Assert.Equal(-0.2, e.Read("S1"), 1e-6);
        p["P1"].Setting = 0.6;
        e.SetCoefficients(Translator.Coefficients(p, t));
        e.Step();
        Assert.Equal(-0.6, e.Read("S1"), 1e-6);
    }

    [Fact]
    public void NewPatchSwitchesAtTheFrameBoundaryAndKeepsTheStates()
    {
        var p = Examples.Oscillator(1, 0.5);
        var e = new Engine(Translator.Build(p)).Started();
        e.Step(123_456);
        double x = e.Read("I2"), v = e.Read("I1");

        p.Summer("S9").In("I2");                 // a new element: the running problem goes on
        e.Load(Translator.Build(p));
        Assert.Equal(x, e.Read("I2"));           // nothing changes before the next frame
        e.Step();
        Assert.Equal(x, e.Read("I2"), 4);
        Assert.Equal(v, e.Read("I1"), 4);
        Assert.Equal(-e.Read("I2"), e.Read("S9"), 9);
    }

    [Fact]
    public void SameInputsGiveTheSameBits()
    {
        long Run()
        {
            var e = new Engine(Translator.Build(Examples.Lorenz())).Started();
            e.Step(300_000);
            return e.ReadRaw("IX") ^ (e.ReadRaw("IY") << 1) ^ (e.ReadRaw("IZ") << 2);
        }
        Assert.Equal(Run(), Run());
    }
}
