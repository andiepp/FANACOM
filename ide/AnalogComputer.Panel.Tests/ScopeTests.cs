using AnalogComputer.Engine;
using AnalogComputer.Panel;

namespace AnalogComputer.Panel.Tests;

/// <summary>The scope's time base and trigger: the same picture in every mode.</summary>
public class ScopeTests
{
    /// <summary>The low-pass example with G1 as a 3 Hz sine of amplitude 0.5 on channel A.</summary>
    private static PanelDocument Sine(double window, double opSeconds = 5)
    {
        var doc = ExampleLibrary.LowPassFilter();
        doc["G1"].Waveform = Waveform.Sine;
        doc["G1"].Frequency = 3;
        doc["G1"].Setting = 0.5;
        doc.Scope.Window = window;
        doc.Run.OpSeconds = opSeconds;
        return doc;
    }

    private static Simulator Start(PanelDocument doc)
    {
        var sim = new Simulator { Paced = false };
        sim.Apply(doc);
        sim.RunFor(0.001);
        return sim;
    }

    [Fact]
    public void ExamplesUseTheOpTimeAsTimeBase()
    {
        Assert.All(ExampleLibrary.All, e => Assert.Equal(0, e.Build().Scope.Window));
        Assert.Equal(0, new PanelDocument().Scope.Window);
    }

    [Fact]
    public void RepetitiveAndManualOpShareTheTimeBase()
    {
        using var rep = Start(Sine(window: 1));
        rep.Repetitive(Sine(window: 1).Run);
        rep.RunFor(1.5);
        var r = rep.Latest!;
        Assert.Equal(1, r.SweepLength);
        Assert.Equal(1, r.Finished[0].Length);     // the first second of the 5 s run, not the whole run

        using var op = Start(Sine(window: 1));
        op.OP();
        op.RunFor(1.5);
        var o = op.Latest!;
        Assert.Equal(1, o.SweepLength);
        Assert.Equal(1, o.Finished[0].Length);

        // both first sweeps start with the run: the same curve, sample for sample
        var a = r.Finished[0].Samples[0];
        var b = o.Finished[0].Samples[0];
        int n = Math.Min(r.Finished[0].Count, o.Finished[0].Count);
        Assert.InRange(n, 1990, 2002);
        for (int k = 0; k < n; k++)
            Assert.Equal(a[k], b[k]);
    }

    [Fact]
    public void RepetitiveSweepShorterThanTheRunWaitsForTheNextRun()
    {
        var doc = Sine(window: 0.25, opSeconds: 1);
        using var sim = Start(doc);
        sim.Repetitive(doc.Run);
        sim.RunFor(2.05);     // two runs of 1 s (+ 10 ms IC each)
        var s = sim.Latest!;
        Assert.Equal(2, s.Finished.Count);
        Assert.All(s.Finished, sw => Assert.Equal(0.0, sw.Samples[0][0], 4));   // each run from phase 0 (one frame in)
        Assert.Equal(TriggerSource.RunStart, s.Trigger);
    }

    [Fact]
    public void OpTimeIsTheDefaultTimeBase()
    {
        var doc = Sine(window: 0, opSeconds: 2);
        using var sim = Start(doc);
        sim.OP();
        sim.RunFor(0.5);
        Assert.Equal(2, sim.Latest!.SweepLength);
        Assert.Equal(2, sim.Latest!.Current!.Length);
    }

    [Fact]
    public void ManualOpTriggersOnChannelARisingThroughZero()
    {
        // 0.5 s is 1.5 periods of 3 Hz: without a trigger each sweep would start half a period later
        using var sim = Start(Sine(window: 0.5));
        sim.OP();
        sim.RunFor(3.2);
        var s = sim.Latest!;
        Assert.Equal(TriggerSource.ChannelA, s.Trigger);
        Assert.True(s.Finished.Count >= 4);
        foreach (var sw in s.Finished.Take(s.Finished.Count - 1))   // the oldest may be the run's first
        {
            Assert.InRange(sw.Samples[0][0], 0, 0.005);             // at zero ...
            Assert.True(sw.Samples[0][1] > sw.Samples[0][0]);       // ... rising
            Assert.Equal(0.5, sw.Samples[0][sw.Count / 6 + 1], 2);  // a quarter period later: the crest
        }
    }

    [Fact]
    public void ManualOpRunsFreeWithoutChannelA()
    {
        var doc = Sine(window: 0.5);
        doc.Scope.Channels[0] = null;
        using var sim = Start(doc);
        sim.OP();
        sim.RunFor(1.2);
        var s = sim.Latest!;
        Assert.Equal(TriggerSource.Free, s.Trigger);
        Assert.Equal(2, s.Finished.Count);
    }

    [Fact]
    public void ManualOpRunsFreeWhenChannelACrossesNoZero()
    {
        var doc = Sine(window: 0.2);
        doc["G1"].Frequency = 0;          // constant: phase 0 of a sine, no crossing ever
        using var sim = Start(doc);
        sim.OP();
        sim.RunFor(1.3);
        var s = sim.Latest!;
        Assert.Equal(TriggerSource.Free, s.Trigger);
        Assert.True(s.Finished.Count >= 3);
    }
}
