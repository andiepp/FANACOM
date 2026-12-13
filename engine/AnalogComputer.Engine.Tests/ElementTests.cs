using AnalogComputer.Engine;

namespace AnalogComputer.Engine.Tests;

/// <summary>Each element against its formula, in machine units.</summary>
public class ElementTests
{
    private static Engine Run(Patch p, Mode mode = Mode.OP, long frames = 1)
    {
        var e = new Engine(Translator.Build(p));
        e.SetMode(mode);
        e.Step(frames);
        return e;
    }

    private static Patch WithReferences()
    {
        var p = new Patch();
        p.Reference("+1", 1);
        p.Reference("-1", -1);
        return p;
    }

    [Fact]
    public void SummerInvertsAndWeighs()
    {
        var p = WithReferences();
        p.Potentiometer("P1", 0.25, "+1");
        p.Potentiometer("P2", 0.03, "-1");
        p.Summer("S1").In("P1").In("P2", 10);       // -(0.25 - 0.3) = 0.05
        Assert.Equal(0.05, Run(p).Read("S1"), 1e-6);   // coefficients resolve 2^-20
    }

    [Fact]
    public void PotentiometersFoldIntoCoefficients()
    {
        var p = WithReferences();
        p.Potentiometer("P1", 0.5, "+1");
        p.Potentiometer("P2", 0.5, "P1");           // a chain: 0.25
        p.Summer("S1").In("P2", 10);
        var t = Translator.Build(p);
        Assert.False(t.HasSlot("P1"));
        Assert.Equal(2.5, t.Terms.Single().Exact, 12);
        Assert.Equal(new[] { "P2", "P1" }, t.Terms.Single().Potentiometers);
        Assert.Equal(-1.25, Run(p).Read("S1"), 9);   // -2.5, limited at the rails
    }

    [Fact]
    public void ProbedPotentiometerHasASlot()
    {
        var p = WithReferences();
        p.Potentiometer("P1", 0.3, "+1").Probed = true;
        Assert.Equal(0.3, Run(p).Read("P1"), 1e-6);
    }

    [Fact]
    public void OverloadLightsAboveOneUnitAndLimitsAtTheRails()
    {
        var p = WithReferences();
        p.Summer("S1").In("-1").In("-1");            // 2 -> 1.25
        p.Summer("S2").In("-1");                     // exactly 1: no overload
        var e = Run(p);
        Assert.Equal(1.25, e.Read("S1"), 9);
        Assert.True(e.Overloaded("S1"));
        Assert.Equal(1.0, e.Read("S2"), 12);
        Assert.False(e.Overloaded("S2"));
        Assert.Equal(new[] { "S1" }, e.OverloadedElements);
    }

    [Fact]
    public void IntegratorRampsInRealTime()
    {
        // y = -(IC + ∫ 0.5 dt) from IC 0.2: after 1 s, -0.7
        var p = WithReferences();
        p.Potentiometer("P1", 0.5, "+1");
        p.Potentiometer("P2", 0.2, "+1");
        p.Integrator("I1").In("P1").Ic("P2");
        var e = new Engine(Translator.Build(p));
        e.StartSingle(1, 1_000_000);
        e.Step(1);
        Assert.Equal(-0.2, e.Read("I1"), 1e-6);
        e.Step(1_000_000);
        Assert.Equal(Mode.OP, e.Mode);
        Assert.Equal(-0.7, e.Read("I1"), 6);
        Assert.Equal(1.0, e.RunTime, 9);
        e.Step(5);                                     // the run is over: HOLD keeps the value
        Assert.Equal(Mode.HOLD, e.Mode);
        Assert.Equal(-0.7, e.Read("I1"), 6);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(100)]
    [InlineData(1000)]
    public void TimeScaleSpeedsUpIntegration(int k0)
    {
        // input 0.1 for 1/k0 seconds always gives -0.1
        var p = WithReferences();
        p.Potentiometer("P1", 0.1, "+1");
        p.Integrator("I1", k0).In("P1");
        var e = Run(p, Mode.OP, 1_000_000 / k0);
        Assert.Equal(-0.1, e.Read("I1"), 6);
    }

    [Fact]
    public void IntegratorOverloadsAtTheRails()
    {
        var p = WithReferences();
        p.Integrator("I1", 10).In("+1");
        var e = Run(p, Mode.OP, 200_000);               // would reach -2
        Assert.Equal(-1.25, e.Read("I1"), 9);
        Assert.True(e.Overloaded("I1"));
    }

    [Fact]
    public void MultiplierMultipliesMachineUnits()
    {
        var p = WithReferences();
        p.Potentiometer("P1", 0.5, "+1");
        p.Potentiometer("P2", 0.5, "-1");
        p.Multiplier("M1", "P1", "P2");
        Assert.Equal(-0.25, Run(p).Read("M1"), 1e-6);
    }

    [Fact]
    public void FunctionGeneratorInterpolates()
    {
        var sin = FunctionTable.From("sin", x => Math.Sin(Math.PI * x) * 0.9);
        var p = WithReferences();
        p.Potentiometer("P1", 0.3, "+1");
        p.Function("F1", sin, "P1");
        Assert.Equal(0.9 * Math.Sin(0.3 * Math.PI), Run(p).Read("F1"), 1e-5);   // 1024 intervals
    }

    [Fact]
    public void ComparatorSwitches()
    {
        var p = WithReferences();
        p.Potentiometer("PA", 0.7, "+1");
        p.Potentiometer("PB", 0.2, "-1");
        p.Potentiometer("PC", 0.4, "+1");
        p.Potentiometer("PD", 0.5, "-1");
        p.Comparator("C1", "PA", "PB").Ctl("PC").Ctl("PD");   // 0.4 - 0.5 < 0: b
        p.Comparator("C2", "PA", "PB").Ctl("PC");             // 0.4 >= 0: a
        var e = Run(p);
        Assert.Equal(-0.2, e.Read("C1"), 1e-6);
        Assert.Equal(0.7, e.Read("C2"), 1e-6);
    }

    [Fact]
    public void AnalogInputIsASource()
    {
        var p = WithReferences();
        p.Input("A0");
        p.Summer("S1").In("A0", 10);
        var e = new Engine(Translator.Build(p));
        e.SetInput("A0", 0.05);
        e.Step();
        Assert.Equal(-0.5, e.Read("S1"), 1e-6);
    }
}
