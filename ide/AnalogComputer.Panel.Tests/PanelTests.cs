using AnalogComputer.Engine;
using AnalogComputer.Panel;

namespace AnalogComputer.Panel.Tests;

using Engine = AnalogComputer.Engine.Engine;

public class PanelTests
{
    [Fact]
    public void ElementsGetTheLowestFreeNumber()
    {
        var doc = new PanelDocument();
        Assert.Equal("I1", doc.Add(ElementType.Integrator, 0, 0).Name);
        Assert.Equal("I2", doc.Add(ElementType.Integrator, 0, 0).Name);
        doc.Remove("I1");
        Assert.Equal("I1", doc.Add(ElementType.Integrator, 0, 0).Name);
        Assert.Equal("A0", doc.Add(ElementType.Input, 0, 0).Name);
        Assert.Equal(14, doc.Free(ElementType.Integrator));
    }

    [Fact]
    public void TheMachineIsFinite()
    {
        var doc = new PanelDocument();
        for (int i = 0; i < 4; i++)
            doc.Add(ElementType.Comparator, 0, 0);
        Assert.Throws<PatchException>(() => doc.Add(ElementType.Comparator, 0, 0));
    }

    [Fact]
    public void AJackTakesOneCord()
    {
        var doc = new PanelDocument();
        doc.Add(ElementType.Reference, 0, 0);
        doc.Add(ElementType.Summer, 0, 0);
        doc.Add(ElementType.Summer, 0, 0);
        doc.Connect("R1", "S1", "in1", 10);
        doc.Connect("S2", "S1", "in1");
        Assert.Single(doc.Wires);
        Assert.Equal("S2", doc.WireAt("S1", "in1")!.From);
        doc.Connect("R1", "S2", "in1", 10);
        doc.Remove("R1");
        Assert.Single(doc.Wires);
    }

    [Fact]
    public void PotentiometerInputHasNoWeight()
    {
        var doc = new PanelDocument();
        doc.Add(ElementType.Reference, 0, 0);
        doc.Add(ElementType.Potentiometer, 0, 0);
        Assert.Equal(1, doc.Connect("R1", "P1", "in", 10).Weight);
    }

    [Fact]
    public void OpenJacksAreZero()
    {
        var doc = new PanelDocument();
        doc.Add(ElementType.Summer, 0, 0);          // nothing plugged
        doc.Add(ElementType.Multiplier, 0, 0);
        doc.Add(ElementType.Comparator, 0, 0);
        doc.Add(ElementType.Function, 0, 0).Function = "cos(πx)";
        doc.Add(ElementType.Reference, 0, 0);
        doc.Connect("R1", "C1", "b");              // a open (0), c open (0 >= 0, so a)
        var (table, error) = PanelCompiler.Build(doc);
        Assert.Null(error);
        var e = new Engine(table!);
        e.Step();
        Assert.Equal(0, e.Read("S1"));
        Assert.Equal(0, e.Read("M1"));
        Assert.Equal(0, e.Read("C1"));
        Assert.Equal(1, e.Read("F1"), 6);           // cos(0)
    }

    [Fact]
    public void ErrorsAreReportedNotThrown()
    {
        var doc = new PanelDocument();
        doc.Add(ElementType.Summer, 0, 0);
        doc.Add(ElementType.Summer, 0, 0);
        doc.Connect("S1", "S2", "in1");
        doc.Connect("S2", "S1", "in1");
        var (table, error) = PanelCompiler.Build(doc);
        Assert.Null(table);
        Assert.Contains("algebraic loop", error);
    }

    [Fact]
    public void ScopeChannelProbesAPotentiometer()
    {
        var doc = ExampleLibrary.HarmonicOscillator();
        Assert.False(PanelCompiler.Build(doc).Table!.HasSlot("P1"));
        doc.Scope.Channels[2] = "P1";
        Assert.True(PanelCompiler.Build(doc).Table!.HasSlot("P1"));
    }

    [Fact]
    public void FilesRoundTrip()
    {
        foreach (var example in ExampleLibrary.All)
        {
            var doc = example.Build();
            string json = PanelFile.Serialize(doc);
            var back = PanelFile.Parse(json);
            Assert.Equal(json, PanelFile.Serialize(back));
            Assert.Equal(doc.Wires.Count, back.Wires.Count);
        }
        Assert.Throws<PatchException>(() => PanelFile.Parse("""{"format":"something else"}"""));
    }

    [Fact]
    public void TurningAPotentiometerKeepsTheStructure()
    {
        var doc = ExampleLibrary.DampedMassSpring();
        var a = PanelCompiler.Build(doc).Table!;
        doc["P2"].Setting = 0.3;
        var b = PanelCompiler.Build(doc).Table!;
        Assert.True(Simulator.SameStructure(a, b));
        doc["I1"].TimeScale = 100;
        Assert.False(Simulator.SameStructure(a, PanelCompiler.Build(doc).Table!));
    }
}
