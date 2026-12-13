using AnalogComputer.Engine;
using AnalogComputer.Panel;

namespace AnalogComputer.Panel.Tests;

/// <summary>Named potentiometer parameters (design 6.10): full scale, the minimum, the file and the equations.</summary>
public class ParameterTests
{
    private static PanelElement Pot(double a = 0.5) => new() { Name = "P1", Kind = ElementKind.Potentiometer, Setting = a };

    [Fact]
    public void FullScaleMapsTheValueToTheSetting()
    {
        var p = Pot(0.25);
        Parameter.Set(p, "k spring", "N/m", null, 100);
        Assert.Equal(0.25, p.Setting);                     // a range keeps a
        Assert.Equal(25, Parameter.Value(p), 9);
        Assert.Equal("25.00", Parameter.Counter(p));
        Assert.Equal("k spring = 25 N/m (0 … 100 N/m)", Parameter.Describe(p));
        Assert.Equal((0.3948, false), Parameter.SettingFor(p, 39.48));
        Assert.Equal((1.0, true), Parameter.SettingFor(p, 150));
        Assert.Equal((0.0, true), Parameter.SettingFor(p, -3));
    }

    [Fact]
    public void TheMinimumOnlyLimitsTheDial()
    {
        var p = Pot(0.1);
        Parameter.Set(p, "g", "m/s²", 2, 20);
        Assert.Equal(0.1, p.Setting);                      // 2 / 20: a was at the minimum already
        Assert.Equal(0.1, Parameter.LowestSetting(p));
        Assert.Equal((0.1, true), Parameter.SettingFor(p, 1));
        Assert.Equal((0.4905, false), Parameter.SettingFor(p, 9.81));   // still value / maximum: no offset
        var q = Pot(0.05);
        Parameter.Set(q, "g", null, 2, 20);
        Assert.Equal(0.1, q.Setting);                      // raised to the minimum
    }

    [Fact]
    public void ARangeIsChecked()
    {
        Assert.Null(Parameter.Check(null, null));
        Assert.Null(Parameter.Check(0, 5));
        Assert.NotNull(Parameter.Check(1, null));
        Assert.NotNull(Parameter.Check(null, 0));
        Assert.NotNull(Parameter.Check(null, -2));
        Assert.NotNull(Parameter.Check(5, 5));
        Assert.NotNull(Parameter.Check(-1, 5));
        Assert.Throws<PatchException>(() => Parameter.Set(Pot(), "x", null, 3, 2));
    }

    [Fact]
    public void WithoutARangeThePotentiometerShowsA()
    {
        var p = Pot(0.395);
        Parameter.Set(p, "k spring", "N/m", null, null);
        Assert.False(Parameter.HasRange(p));
        Assert.Null(p.Unit);
        Assert.Equal(0.395, Parameter.Value(p));
        Assert.Equal("0.395", Parameter.Counter(p));
        Assert.Equal("k spring", Parameter.Describe(p));
    }

    [Theory]
    [InlineData(39.4784, "39.48")]
    [InlineData(1.25664, "1.257")]
    [InlineData(0.125664, "0.1257")]
    [InlineData(1250, "1250")]
    [InlineData(100, "100.0")]
    public void CountersFitTheWindow(double value, string shown)
    {
        var p = Pot();
        Parameter.Set(p, "x", null, null, 10000);
        p.Setting = value / 10000;
        Assert.Equal(shown, Parameter.Counter(p));
    }

    [Fact]
    public void TheDampedMassSpringNamesItsParameters()
    {
        var doc = ExampleLibrary.DampedMassSpring();
        var k = doc["P1"];
        Assert.True(Parameter.HasRange(k));
        Assert.Equal(4 * Math.PI * Math.PI / 100, k.Setting, 6);        // the same coefficient as before
        Assert.Equal(2 * 0.1 * 2 * Math.PI / 10, doc["P2"].Setting, 6);
        Assert.Equal(0.8, doc["P3"].Setting);
        string eq = Equations.Text(doc);
        Assert.Contains("Parameters", eq);
        Assert.Contains("k spring", eq);
        Assert.Contains("39.48 N/m", eq);
        Assert.Contains("1.257 N·s/m", eq);
    }

    [Fact]
    public void ParametersSurviveTheFile()
    {
        var doc = ExampleLibrary.DampedMassSpring();
        var again = PanelFile.Parse(PanelFile.Serialize(doc));
        var k = again["P1"];
        Assert.Equal(("k spring", "N/m", (double?)100), (k.Label, k.Unit, k.Maximum));
        Assert.Equal(doc["P1"].Setting, k.Setting);
        Assert.Equal(PanelFile.Serialize(doc), PanelFile.Serialize(again));
        // a broken range is refused
        string json = PanelFile.Serialize(doc).Replace("\"maximum\": 100", "\"maximum\": -1");
        Assert.NotEqual(PanelFile.Serialize(doc), json);
        Assert.Throws<PatchException>(() => PanelFile.Parse(json));
        // the patch runs as one without parameters: the engine sees only a
        var plain = ExampleLibrary.DampedMassSpring();
        foreach (var p in plain.Elements.Where(e => e.Kind == ElementKind.Potentiometer))
            Parameter.Set(p, p.Label, null, null, null);
        double Run(PanelDocument d)
        {
            var e = new Engine.Engine(PanelCompiler.Build(d).Table!);
            e.SetMode(Mode.IC);
            e.Step();
            e.SetMode(Mode.OP);
            e.Step(300_000);
            return e.Read("S1");
        }
        Assert.Equal(Run(plain), Run(doc));
    }
}
