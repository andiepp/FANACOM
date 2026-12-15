using System.Text.RegularExpressions;
using AnalogComputer.Engine;
using AnalogComputer.Panel;

namespace AnalogComputer.Panel.Tests;

/// <summary>Rotation, cord routes, the global time scale, the equations view and the scaling help.</summary>
public class EditingTests
{
    /// <summary>The equations with the alignment spaces taken out.</summary>
    private static string Eq(PanelDocument doc) => Regex.Replace(Equations.Text(doc), " +", " ");

    [Fact]
    public void AModulePluggedOnTheRackComesOntoThePatchByName()
    {
        var doc = ExampleLibrary.HarmonicOscillator();
        var s20 = doc.Add(ElementType.Summer, 400, 300, "S20");
        Assert.Equal("S20", s20.Name);
        Assert.Throws<PatchException>(() => doc.Add(ElementType.Summer, 0, 0, "S20"));   // already there
        Assert.Throws<PatchException>(() => doc.Add(ElementType.Summer, 0, 0, "S33"));   // the machine has 32
        Assert.Throws<PatchException>(() => doc.Add(ElementType.Summer, 0, 0, "I9"));    // not a summer
        Assert.Equal("A0", doc.Add(ElementType.Input, 0, 0, "A0").Name);                 // inputs count from 0
        Assert.Equal("S2", doc.Add(ElementType.Summer, 0, 0).Name);                      // the lowest free one still
    }

    [Fact]
    public void AnElementTakesAnotherFreeNumberWithItsCordsAndChannel()
    {
        var doc = ExampleLibrary.HarmonicOscillator();
        RackPlan.Complete(doc);
        doc.WireAt("I2", "in1")!.Route = [new Bend(300, 200)];
        int channel = Array.IndexOf(doc.Scope.Channels, "I2");
        var cords = doc.Wires.Count(w => w.From == "I2" || w.To == "I2");
        string before = Eq(doc);
        Assert.True(cords > 0);

        doc.Rename("I2", "I7");
        Assert.Null(doc.Find("I2"));
        Assert.Equal(cords, doc.Wires.Count(w => w.From == "I7" || w.To == "I7"));
        Assert.DoesNotContain(doc.Wires, w => w.From == "I2" || w.To == "I2");
        Assert.Equal([new Bend(300, 200)], doc.WireAt("I7", "in1")!.Route!);
        if (channel >= 0)
            Assert.Equal("I7", doc.Scope.Channels[channel]);
        Assert.NotNull(doc.Rack!.ModuleOf("I7"));                       // its place on the rack: I7's
        Assert.Equal(before.Replace("I2", "I7"), Eq(doc));                 // the same machine, another number

        Assert.Throws<PatchException>(() => doc.Rename("I7", "I1"));     // I1 is taken
        Assert.Throws<PatchException>(() => doc.Rename("I7", "I17"));    // the Arty has 16
        Assert.Throws<PatchException>(() => doc.Rename("I7", "S9"));     // not an integrator
        doc.Rename("I7", "I7");                                          // its own: nothing happens
        Assert.NotNull(doc.Find("I7"));
    }

    [Fact]
    public void TheNumberChoiceListsEveryNameOfTheKind()
    {
        var doc = new PanelDocument { Profile = BoardProfile.Max1000 };
        var a0 = doc.Add(ElementType.Input, 0, 0);
        doc.Add(ElementType.Input, 0, 100);
        var names = doc.NamesFor(a0).ToList();
        Assert.Equal(["A0", "A1", "A2", "A3", "A4", "A5", "A6", "A7"], names.Select(n => n.Name));
        Assert.Equal(["A1"], names.Where(n => n.Taken).Select(n => n.Name));
        doc.Rename("A0", "A5");
        Assert.Equal("A0", doc.Add(ElementType.Input, 0, 200).Name);    // the lowest free one: A0 is free again

        var led = doc.Add(ElementType.Lamp, 0, 300);
        Assert.Equal(8, doc.NamesFor(led).Count());                       // LED0 .. LED7
        doc.Rename(led.Name, "LED3");
        Assert.Equal("LED3", led.Name);
        Assert.Empty(doc.NamesFor(doc.Add(ElementType.Reference, 0, 400)));   // references: no limit, no list

        doc.Profile = BoardProfile.ArtyZ7;
        Assert.Equal(9, doc.NamesFor(doc["A5"]).Count());                 // A0 .. A8
    }

    [Fact]
    public void RotationRoutesAndTimeScaleSurviveTheFile()
    {
        var doc = ExampleLibrary.HarmonicOscillator();
        doc["I1"].Rotation = 90;
        doc["S1"].Rotation = 270;
        doc.WireAt("I2", "in1")!.Route = [new Bend(300, 200), new Bend(300, 260)];
        doc.Run.TimeScale = 10;
        var back = PanelFile.Parse(PanelFile.Serialize(doc));
        Assert.Equal(90, back["I1"].Rotation);
        Assert.Equal(270, back["S1"].Rotation);
        Assert.Equal(0, back["I2"].Rotation);
        Assert.Equal([new Bend(300, 200), new Bend(300, 260)], back.WireAt("I2", "in1")!.Route!);
        Assert.Null(back.WireAt("S1", "in1")!.Route);
        Assert.Equal(10, back.Run.TimeScale);
    }

    [Fact]
    public void OldFilesReadWithDefaults()
    {
        var doc = PanelFile.Parse("""
            { "format": "fpga-analog-computer-patch", "version": 1, "title": "old",
              "elements": [ { "name": "I1", "kind": "Integrator", "x": 40, "y": 40 },
                            { "name": "S1", "kind": "Summer", "x": 200, "y": 40 } ],
              "wires": [ { "from": "I1", "to": "S1", "port": "in1", "weight": 1 } ],
              "run": { "opSeconds": 2 } }
            """);
        Assert.Equal(0, doc["I1"].Rotation);
        Assert.Null(doc.Wires[0].Route);
        Assert.Equal(1, doc.Run.TimeScale);
    }

    [Fact]
    public void ANewWeightKeepsTheCordsRoute()
    {
        var doc = ExampleLibrary.HarmonicOscillator();
        doc.WireAt("I2", "in1")!.Route = [new Bend(300, 200)];
        doc.Connect("I1", "I2", "in1", 10);
        Assert.Equal(10, doc.WireAt("I2", "in1")!.Weight);
        Assert.Equal([new Bend(300, 200)], doc.WireAt("I2", "in1")!.Route!);
        doc.Connect("S1", "I2", "in1");                 // another cord into the jack: routed anew
        Assert.Null(doc.WireAt("I2", "in1")!.Route);
    }

    [Fact]
    public void GlobalTimeScaleMultipliesEveryK0()
    {
        var doc = ExampleLibrary.HarmonicOscillator();      // k0 = 10 on both integrators
        doc.Run.TimeScale = 100;
        var (table, error) = PanelCompiler.Build(doc);
        Assert.Null(error);
        Assert.All(table!.Entries.Where(e => e.Name is "I1" or "I2"), e => Assert.Equal(1000, e.TimeScale));

        doc.Run.TimeScale = 1000;
        (table, error) = PanelCompiler.Build(doc);
        Assert.Null(table);
        Assert.Contains("k0 = 10 × time scale 1000 = 10000", error);
    }

    [Fact]
    public void GlobalTimeScaleRunsTheOscillatorFaster()
    {
        // 1 Hz with time scale 1: the first zero crossing after 0.25 s; with ×10 after 25 ms
        var doc = ExampleLibrary.HarmonicOscillator();
        doc.Run.TimeScale = 10;
        var e = new Engine.Engine(PanelCompiler.Build(doc).Table!);
        e.SetMode(Mode.IC);
        e.Step();
        e.SetMode(Mode.OP);
        e.Step(24_000);
        Assert.True(e.Read("S1") > 0);
        e.Step(2_000);
        Assert.True(e.Read("S1") < 0);
    }

    [Fact]
    public void EquationsOfTheHarmonicOscillator()
    {
        string text = Eq(ExampleLibrary.HarmonicOscillator());
        // ẍ = −ω²x in machine variables: I1 = v = ẋ/10 inverted twice, I2 = −x
        Assert.Contains("dI1/dt = 3.9478·I2", text);
        Assert.Contains("dI2/dt = −10·I1", text);
        Assert.Contains("I2(0) = −0.8", text);
        Assert.Contains("S1 = −I2", text);
        Assert.Contains("A = S1", text);
    }

    [Fact]
    public void EquationsShowTheGlobalTimeScaleAndProducts()
    {
        var doc = ExampleLibrary.Lorenz();
        doc.Run.TimeScale = 10;
        string text = Eq(doc);
        Assert.Contains("global time scale ×10", text);
        Assert.Contains("I1·I3", text);           // the product x·z of the Lorenz system
        Assert.DoesNotContain("P", text.Split("Scope")[0].Split("Summers")[0]);   // potentiometers are written out
    }

    [Fact]
    public void EquationsOfFunctionsComparatorsAndGenerators()
    {
        string pendulum = Eq(ExampleLibrary.Pendulum());
        Assert.Contains("sin(π·", pendulum);
        string ball = Eq(ExampleLibrary.BouncingBall());
        Assert.Contains(" if ", ball);
        string lp = Eq(ExampleLibrary.LowPassFilter());
        Assert.Contains("G1 = 0.8·square(1 Hz·t)", lp);
    }

    [Fact]
    public void ScalingFactor()
    {
        Assert.Equal(0.64, Scaling.Factor(1.25));
        Assert.Equal(0.84, Scaling.Factor(0.95));
        Assert.Equal(10, Scaling.Factor(0.05));
        Assert.Equal(1.6, Scaling.Factor(0.5));
    }

    [Fact]
    public void ScalingHelpNamesTheCords()
    {
        var doc = ExampleLibrary.HarmonicOscillator();
        var peaks = new Dictionary<string, double> { ["S1"] = 1.25, ["I1"] = 0.5, ["I2"] = 0.05 };
        var advice = Scaling.Analyze(doc, n => peaks.TryGetValue(n, out double p) ? p : null, n => n == "S1");
        Assert.Equal(["S1", "I2"], advice.Select(a => a.Element));

        var s1 = advice[0];
        Assert.Equal(Scaling.Level.Overload, s1.Level);
        Assert.Equal(0.64, s1.Factor);
        var cin = Assert.Single(s1.Inputs);
        Assert.Equal("I2 → S1.in1: put a potentiometer at 0.64 into it", cin.Text);
        var cout = Assert.Single(s1.Outputs);
        Assert.Equal("S1 → P1.in: P1 0.395 → 0.617", cout.Text);
        Assert.Contains("The scope then shows S1 × 0.64", s1.Note);

        var i2 = advice[1];
        Assert.Equal(Scaling.Level.Low, i2.Level);
        Assert.Equal(10, i2.Factor);
        Assert.Contains(i2.Inputs, c => c.Text == "I1 → I2.in1: weight 10");
        Assert.Contains(i2.Inputs, c => c.Text.StartsWith("P2 → I2.ic: P2 0.8 → ", StringComparison.Ordinal));
        Assert.Contains(i2.Outputs, c => c.Text == "I2 → S1.in1: put a potentiometer at 0.1 into it");
    }

    [Fact]
    public void RepetitiveRunKeepsTheLastCompleteRunsPeaks()
    {
        using var sim = new Simulator { Paced = false };
        var doc = ExampleLibrary.HarmonicOscillator();
        doc.Run.OpSeconds = 1;
        sim.Apply(doc);
        sim.Repetitive(doc.Run);
        sim.RunFor(0.5);
        Assert.Null(sim.Latest!.LastRun);                  // no run complete yet
        sim.RunFor(0.6);                                   // the first run is over, the second has just begun
        var s = sim.Latest!;
        Assert.NotNull(s.LastRun);
        Assert.Equal(0.8, s.LastRun!.PeakOf("S1"), 3);     // a whole period: the full amplitude
        Assert.True(s.PeakOf("I1") < 0.5 * s.LastRun.PeakOf("I1"));   // the velocity starts at 0: this run is still small
    }

    [Fact]
    public void ScalingHelpOfAWellScaledRunIsEmpty()
    {
        using var sim = new Simulator { Paced = false };
        var doc = ExampleLibrary.HarmonicOscillator();
        sim.Apply(doc);
        sim.Repetitive(doc.Run);
        sim.RunFor(2);
        var s = sim.Latest!;
        var advice = Scaling.Analyze(doc, n => s.Has(n) ? s.PeakOf(n) : null, s.Overloaded);
        Assert.Empty(advice);
    }
}
