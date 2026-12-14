using AnalogComputer.Engine;
using AnalogComputer.Panel;

namespace AnalogComputer.Panel.Tests;

using Engine = AnalogComputer.Engine.Engine;

/// <summary>Every example runs without overload and uses the machine units well; some check the physics.</summary>
public class ExampleTests
{
    public static TheoryData<string> Titles => [.. ExampleLibrary.All.Select(e => e.Title)];

    private static PanelDocument Doc(string title) => ExampleLibrary.All.Single(e => e.Title == title).Build();

    /// <summary>The MAX1000 example: frames of 2 µs, so a second is half the steps.</summary>
    private static long Steps(PanelDocument doc, double seconds) => (long)(seconds / PanelCompiler.Build(doc).Table!.Formats.FrameSeconds);

    private static Engine Start(PanelDocument doc)
    {
        var (table, error) = PanelCompiler.Build(doc);
        Assert.True(error is null, error);
        var e = new Engine(table!);
        // the inputs and the board's switches and buttons as SIM sets them
        foreach (var i in doc.Elements.Where(x => x.Kind is ElementKind.Input or ElementKind.Accel))
            e.SetInput(i.Name, i.Setting);
        foreach (var (name, value) in BoardSupport.KeyValues(doc))
            e.SetInput(name, value);
        e.SetMode(Mode.IC);
        e.Step();
        e.SetMode(Mode.OP);
        return e;
    }

    [Theory]
    [MemberData(nameof(Titles))]
    public void RunsInsideTheMachineUnits(string title)
    {
        var doc = Doc(title);
        var e = Start(doc);
        e.Step(Steps(doc, doc.Run.OpSeconds));
        Assert.True(!e.AnyOverload, $"overload: {string.Join(", ", e.OverloadedElements)}");
        foreach (var name in doc.Scope.Channels.Where(c => c is not null))
            Assert.InRange(e.Peak(name!), 0.05, 1.0);
        foreach (var i in doc.Elements.Where(x => x.Kind == ElementKind.Integrator))
            Assert.True(e.Peak(i.Name) <= 0.95, $"{i.Name} peak {e.Peak(i.Name):0.000}");
    }

    [Fact]
    public void HarmonicOscillatorRunsAtOneHertz()
    {
        var e = Start(Doc("Harmonic oscillator"));
        e.Step(1_000_000);
        Assert.Equal(0.8, e.Read("S1"), 4);
    }

    [Fact]
    public void PendulumSwingsSlowerThanSmallAngles()
    {
        var e = Start(Doc("Pendulum (sin from a function generator)"));
        // first time X crosses zero downwards = a quarter period
        double previous = e.Read("S1");
        long frames = 0;
        while (true)
        {
            e.Step(100);
            frames += 100;
            double x = e.Read("S1");
            if (previous > 0 && x <= 0)
                break;
            previous = x;
        }
        double period = 4 * frames * 1e-6;
        Assert.InRange(period, 2.0, 2.12);   // 2.06 s for 162° (elliptic integral), 1 s for small swings
    }

    [Fact]
    public void BouncingBallLosesEnergyAtEachBounce()
    {
        var e = Start(Doc("Bouncing ball (comparator)"));
        var peaks = new List<double>();
        double h1 = e.Read("I2"), h0 = h1;
        for (int ms = 0; ms < 5000; ms++)
        {
            e.Step(1000);
            double h = e.Read("I2");
            if (h1 > h0 && h1 >= h)
                peaks.Add(h1);
            h0 = h1;
            h1 = h;
        }
        Assert.True(peaks.Count >= 3, $"peaks {peaks.Count}");
        double ratio = peaks[1] / peaks[0];
        Assert.InRange(ratio, 0.55, 0.72);   // e² = 0.64 with a coefficient of restitution of 0.8
    }

    [Fact]
    public void HeatSettlesToAStraightLine()
    {
        var e = Start(Doc("Heat conduction in a rod"));
        e.Step(6_000_000);
        Assert.Equal(0.8, e.Read("S1"), 3);
        Assert.Equal(0.6, e.Read("S2"), 3);
        Assert.Equal(0.4, e.Read("S3"), 3);
        Assert.Equal(0.2, e.Read("S4"), 3);
    }

    [Fact]
    public void SimulatorCapturesRepetitiveRuns()
    {
        using var sim = new Simulator { Paced = false };
        var doc = Doc("Harmonic oscillator");
        doc.Run.OpSeconds = 0.5;
        sim.Apply(doc);
        sim.Repetitive(doc.Run);
        sim.RunFor(1.2);
        var s = sim.Latest!;
        Assert.Equal(2, s.Finished.Count);
        var sweep = s.Finished[0];
        Assert.Equal("S1", sweep.Channels[0]);
        Assert.InRange(sweep.Count, 1900, 2002);
        Assert.Equal(0.8, sweep.Samples[0][0], 3);
        Assert.Equal(-0.8, sweep.Samples[0][sweep.Count - 1], 2);   // half a period later
    }

    [Fact]
    public void PotentiometerTurnedWhileANewTableWaits()
    {
        using var sim = new Simulator { Paced = false };
        var doc = Doc("Harmonic oscillator");
        sim.Apply(doc);
        sim.RunFor(0.01);
        doc.Scope.Channels[2] = "P1";          // new structure: P1 gets a slot
        sim.Apply(doc);
        doc["P1"].Setting = 0.25;              // same structure as the waiting table
        sim.Apply(doc);
        sim.RunFor(0.01);
        Assert.Null(sim.Fault);
        Assert.True(sim.Latest!.Table.HasSlot("P1"));
        Assert.Equal(0.25 * sim.Latest.Value("S1"), sim.Latest.Value("P1"), 5);
    }

    [Fact]
    public void SimulatorTakesATurnedPotentiometerLive()
    {
        using var sim = new Simulator { Paced = false };
        var doc = Doc("Damped mass-spring system");
        sim.Apply(doc);
        sim.OP();
        sim.RunFor(0.3);
        var before = sim.Latest!;
        doc["P2"].Setting = 0;
        sim.Apply(doc);
        sim.RunFor(0.001);
        var after = sim.Latest!;
        Assert.Same(before.Table, after.Table);           // the same table, only coefficients changed
        Assert.True(after.RunTime > before.RunTime);       // the run went on
    }
}

/// <summary>Real-time pacing needs the CPU to itself: this runs alone (a loaded PC makes it fail, not the code).</summary>
[CollectionDefinition("RealTime", DisableParallelization = true)]
public class RealTimeCollection;

[Collection("RealTime")]
public class RealTimeTests
{
    [Fact]
    public void SimulatorKeepsRealTime()
    {
        using var sim = new Simulator();
        sim.Apply(ExampleLibrary.Lorenz());
        sim.OP();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Thread.Sleep(2500);
        sim.Sync();
        double wall = clock.Elapsed.TotalSeconds;
        var s = sim.Latest!;
        Assert.InRange(s.RunTime, wall * 0.9, wall + 0.05);   // machine time follows the wall clock, never ahead
        Assert.True(s.Speed > 0.9, $"speed {s.Speed}");
    }
}
