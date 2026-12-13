using AnalogComputer.Engine;
using AnalogComputer.Panel;

namespace AnalogComputer.Panel.Tests;

/// <summary>The configurable rack (design 6.9): modules, names, places, the file, and the rack a patch gets.</summary>
public class RackTests
{
    private static void AssertSound(PanelDocument doc)
    {
        var rack = doc.Rack!;
        // every element of the patch (but the analog inputs) on exactly one module
        foreach (var e in doc.Elements.Where(e => RackPlan.Modular(e.Kind)))
            Assert.Single(rack.Modules, m => m.Elements.Contains(e.Name));
        var all = rack.Modules.SelectMany(m => m.Elements).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
        foreach (var m in rack.Modules)
        {
            Assert.True(m.At >= 0 && m.At + m.Kind.Width <= RackSetup.Width);
            Assert.True(m.Elements.Count <= m.Kind.Count);
            Assert.All(m.Elements, n => Assert.StartsWith(ElementType.Of(m.Kind.Kind).Prefix, n));
            Assert.True(rack.Fits(m.Kind.Width, m.Row, m.At, m), $"{m.Type} overlaps");
        }
    }

    [Fact]
    public void EveryExampleGetsACompactRack()
    {
        foreach (var ex in ExampleLibrary.All)
        {
            var doc = ex.Build();
            Assert.Null(doc.Rack);
            RackPlan.Complete(doc);
            AssertSound(doc);
            // compact: far fewer modules' worth of elements than the machine has
            Assert.True(doc.Rack!.Modules.Sum(m => m.Kind.Width) <= 3 * RackSetup.Width, ex.Title);
        }
    }

    [Fact]
    public void TheHarmonicOscillatorsRack()
    {
        var doc = ExampleLibrary.HarmonicOscillator();
        RackPlan.Complete(doc);
        var types = doc.Rack!.Modules.Select(m => m.Type).ToList();
        // two integrators and a summer as single modules, a block of references and one of potentiometers
        Assert.Equal(2, types.Count(t => t == "integrator"));
        Assert.Equal(1, types.Count(t => t == "summer"));
        Assert.Equal(["R1", "R2", "R3", "R4"], doc.Rack.Modules.Single(m => m.Type == "references4").Elements);
        Assert.Equal(["P1", "P2", "P3", "P4"], doc.Rack.Modules.Single(m => m.Type == "pots4").Elements);
        Assert.Equal(1, doc.Rack.Rows);
    }

    [Fact]
    public void AModuleTakesTheLowestFreeNumbers()
    {
        var doc = new PanelDocument { Rack = new RackSetup() };
        var a = RackPlan.Place(doc, "integrators4", 0, 0);
        var b = RackPlan.Place(doc, "integrators4", 0, 4);
        Assert.Equal(["I1", "I2", "I3", "I4"], a.Elements);
        Assert.Equal(["I5", "I6", "I7", "I8"], b.Elements);
        Assert.Equal(8, RackPlan.Left(doc, RackModuleType.Get("integrator")));
        Assert.Throws<PatchException>(() => RackPlan.Place(doc, "summers4", 0, 6));    // overlaps b
        Assert.Throws<PatchException>(() => RackPlan.Place(doc, "summers4", 0, 22));   // past the row's end
        RackPlan.Place(doc, "integrators4", 1, 0);
        RackPlan.Place(doc, "integrators4", 1, 4);
        Assert.Equal(0, RackPlan.Left(doc, RackModuleType.Get("integrator")));
        Assert.Throws<PatchException>(() => RackPlan.Place(doc, "integrator", 2, 0));  // the machine has 16
        Assert.Equal(int.MaxValue, RackPlan.Left(doc, RackModuleType.Get("references4")));
    }

    [Fact]
    public void PlacingASymbolAddsAModule()
    {
        var doc = new PanelDocument { Rack = new RackSetup() };
        var i = doc.Add(ElementType.Integrator, 0, 0);
        var p = doc.Add(ElementType.Potentiometer, 0, 0);
        var a = doc.Add(ElementType.Input, 0, 0);
        Assert.Equal("integrator", doc.Rack.ModuleOf(i.Name)!.Type);
        // potentiometers come in blocks: the rest of the block holds free ones
        Assert.Equal(["P1", "P2", "P3", "P4"], doc.Rack.ModuleOf(p.Name)!.Elements);
        Assert.Null(doc.Rack.ModuleOf(a.Name));   // the inputs are in the fixed section
        // the next potentiometer is P2, already on the block: no second module
        var p2 = doc.Add(ElementType.Potentiometer, 0, 0);
        Assert.Equal("P2", p2.Name);
        Assert.Equal(2, doc.Rack.Modules.Count);
        AssertSound(doc);
    }

    [Fact]
    public void MovingAndRemovingModules()
    {
        var doc = ExampleLibrary.DampedMassSpring();
        RackPlan.Complete(doc);
        var pots = doc.Rack!.Modules.Single(m => m.Type == "pots4");
        Assert.True(RackPlan.Move(doc, pots, 3, 10));
        Assert.Equal((1, 10), (pots.Row, pots.At));                // the empty rows between close up
        var other = doc.Rack.Modules.First(m => m != pots);
        Assert.False(RackPlan.Move(doc, other, 1, 10));             // taken by the potentiometers
        int wires = doc.Wires.Count;
        RackPlan.Remove(doc, pots);
        Assert.All(["P1", "P2", "P3"], n => Assert.Null(doc.Find(n)));
        Assert.True(doc.Wires.Count < wires);
        Assert.DoesNotContain(pots, doc.Rack.Modules);
    }

    [Fact]
    public void TheRackIsSavedWithThePatch()
    {
        var doc = ExampleLibrary.Lorenz();
        RackPlan.Complete(doc);
        RackPlan.Place(doc, "summers4", doc.Rack!.Rows, 3);
        var again = PanelFile.Parse(PanelFile.Serialize(doc));
        Assert.Equal(PanelFile.Serialize(doc), PanelFile.Serialize(again));
        Assert.Equal(doc.Rack.Modules.Count, again.Rack!.Modules.Count);
        // a file without a rack has none until the IDE makes one
        var old = PanelFile.Parse(PanelFile.Serialize(ExampleLibrary.Lorenz()));
        Assert.Null(old.Rack);
        // a broken rack is refused
        string json = PanelFile.Serialize(doc).Replace("\"summers4\"", "\"integrators4\"");
        Assert.Throws<PatchException>(() => PanelFile.Parse(json));
    }

    [Fact]
    public void ANewPatchKeepsTheRack()
    {
        var doc = ExampleLibrary.Lorenz();
        RackPlan.Complete(doc);
        var fresh = new PanelDocument { Rack = RackPlan.Reuse(doc.Rack) };
        Assert.Empty(fresh.Elements);
        Assert.Equal(doc.Rack!.Modules.Select(m => (m.Type, m.Row, m.At)), fresh.Rack.Modules.Select(m => (m.Type, m.Row, m.At)));
        Assert.NotSame(doc.Rack.Modules[0], fresh.Rack.Modules[0]);
        var starter = RackPlan.Starter();
        Assert.Equal(1, starter.Rows);
        Assert.Contains(starter.Modules, m => m.Type == "integrators4");
    }
}
