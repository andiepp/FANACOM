using AnalogComputer.Engine;
using AnalogComputer.Panel;

namespace AnalogComputer.Panel.Tests;

/// <summary>The frame per patch (design D8) as the IDE builds and simulates it.</summary>
public class FrameTests
{
    [Fact]
    public void EveryExampleRunsOnTheOneMicrosecondFrame()
    {
        foreach (var example in ExampleLibrary.All)
        {
            var doc = example.Build();
            var (table, error) = PanelCompiler.Build(doc);
            Assert.True(error is null, error);
            Assert.True(table!.Formats.FrameSeconds == doc.Profile.FrameChoices[0], $"{example.Title}: {doc.Profile.FrameClocks(table)} clocks");
        }
    }

    /// <summary>A ramp integrator beside a chain of summers too long for the 1 µs frame.</summary>
    private static PanelDocument LongChain()
    {
        var doc = new PanelDocument();
        doc.Add(ElementType.Reference, 0, 0);
        doc.Add(ElementType.Integrator, 100, 0);
        doc.Connect("R1", "I1", "in1");
        for (int k = 1; k <= 24; k++)
        {
            doc.Add(ElementType.Summer, 100 * k, 200);
            doc.Connect(k == 1 ? "R1" : $"S{k - 1}", $"S{k}", "in1");
        }
        return doc;
    }

    [Fact]
    public void ALongChainGetsTheTwoMicrosecondFrame()
    {
        var (table, error) = PanelCompiler.Build(LongChain());
        Assert.True(error is null, error);
        Assert.Equal(2e-6, table!.Formats.FrameSeconds);
    }

    [Fact]
    public void TheSimulatorKeepsMachineTimeOnTheLongFrame()
    {
        using var sim = new Simulator { Paced = false };
        sim.Apply(LongChain());
        sim.OP();
        sim.RunFor(0.1);
        var s = sim.Latest!;
        Assert.Equal(0.1, s.RunTime, 1e-9);
        Assert.Equal(0.1, Math.Abs(s.Value("I1")), 1e-6);
    }
}
