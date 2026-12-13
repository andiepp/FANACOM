using AnalogComputer.Engine;
using AnalogComputer.Panel;
using H = AnalogComputer.Engine.HardwareImage;

namespace AnalogComputer.Panel.Tests;

using Engine = AnalogComputer.Engine.Engine;

/// <summary>The board support package (design 6.11): switches, buttons and RGB LEDs as elements of the patch.</summary>
public class BoardSupportTests
{
    [Fact]
    public void TheBoardsElementsAreNamedAsOnTheBoard()
    {
        var doc = new PanelDocument();
        Assert.Equal("SW0", doc.Add(ElementType.Switch, 0, 0).Name);
        Assert.Equal("SW1", doc.Add(ElementType.Switch, 0, 0).Name);
        Assert.Throws<PatchException>(() => doc.Add(ElementType.Switch, 0, 0));     // two on the board
        Assert.Equal("BTN0", doc.Add(ElementType.Button, 0, 0).Name);
        Assert.Equal("BTN3", doc.Add(ElementType.Button, 0, 0, "BTN3").Name);
        Assert.Equal("LD4", doc.Add(ElementType.Led, 0, 0).Name);
        Assert.Equal("LD5", doc.Add(ElementType.Led, 0, 0).Name);
        Assert.Throws<PatchException>(() => doc.Add(ElementType.Led, 0, 0, "LD3"));  // LD0..LD3 are the lamps
        Assert.Equal([0, 1, 2, 5], doc.Elements.Where(e => BoardSupport.IsKey(e.Kind)).Select(BoardSupport.KeyIndex));
        Assert.Equal(4, BoardSupport.ColourIndex(doc["LD5"], "g"));
    }

    [Fact]
    public void ASwitchIsAnInputToTheEngine()
    {
        var doc = new PanelDocument();
        var sw = doc.Add(ElementType.Switch, 0, 0);
        var i = doc.Add(ElementType.Integrator, 100, 0);
        doc.Connect(sw.Name, i.Name, "in1");
        var (table, error) = PanelCompiler.Build(doc);
        Assert.Null(error);
        Assert.True(table!.HasSlot("SW0"));
        Assert.Equal(0, BoardSupport.KeyValue(sw));
        sw.OffValue = -1;
        Assert.Equal(-1, BoardSupport.KeyValue(sw));
        sw.Setting = 1;
        Assert.Equal(1, BoardSupport.KeyValue(sw));
        // the integrator runs down at 1 MU/s with the switch on
        var e = new Engine(table);
        foreach (var (name, value) in BoardSupport.KeyValues(doc))
            e.SetInput(name, value);
        e.SetMode(Mode.IC);
        e.Step();
        e.SetMode(Mode.OP);
        e.Step(250_000);
        Assert.Equal(-0.25, e.Read("I1"), 3);
    }

    [Fact]
    public void AnLedShowsASlotAndHasNoOutput()
    {
        var doc = new PanelDocument();
        var r = doc.Add(ElementType.Reference, 0, 0);
        var p = doc.Add(ElementType.Potentiometer, 0, 0);
        var led = doc.Add(ElementType.Led, 0, 0);
        doc.Connect(r.Name, p.Name, "in");
        doc.Connect(p.Name, led.Name, "b");
        Assert.Throws<PatchException>(() => doc.Connect(led.Name, p.Name, "in"));
        Assert.False(led.Type.HasOutput);
        var (table, error) = PanelCompiler.Build(doc);
        Assert.Null(error);
        Assert.True(table!.HasSlot("P1"));             // the potentiometer on the LED gets a slot of its own
        Assert.Contains("LD4 b", Equations.Text(doc));
        Assert.Equal(0, H.LedCode(-5));
        Assert.Equal(0x8000, H.LedCode(1 << 29));
        Assert.Equal(65535, H.LedCode(1 << 30));
    }

    [Fact]
    public void SwitchesSurviveTheFileButtonsDoNot()
    {
        var doc = new PanelDocument();
        var sw = doc.Add(ElementType.Switch, 0, 0);
        var btn = doc.Add(ElementType.Button, 0, 0);
        sw.Setting = 1;
        btn.Setting = 1;      // pressed while the file is saved
        btn.OffValue = -1;
        var again = PanelFile.Parse(PanelFile.Serialize(doc));
        Assert.Equal(1, again["SW0"].Setting);
        Assert.Equal(0, again["BTN0"].Setting);
        Assert.Equal(-1, again["BTN0"].OffValue);
        Assert.Equal(0, again["SW0"].OffValue);
    }

    [Fact]
    public void TheBoardsElementsStayOffTheModules()
    {
        var doc = ExampleLibrary.SwitchAndLed();
        RackPlan.Complete(doc);
        Assert.DoesNotContain(doc.Rack!.Modules, m => m.Elements.Contains("SW0") || m.Elements.Contains("LD4"));
        Assert.True(doc.Rack.Modules.Count > 0);
        Assert.Equal(1u << 8 | 7, (uint)H.LedWord(7, true));
        Assert.Equal(1u << 9 | 1u << 8 | 3, (uint)H.KeyWord(3, true, true));
    }

    [Fact]
    public void AStoredPatchCarriesTheMapsOnlyForABoardWithThePackage()
    {
        var doc = ExampleLibrary.SwitchAndLed();
        var run = new RunSettings { IcSeconds = 0.01, OpSeconds = 8, Mode = RunMode.Repetitive };
        var (old, _) = StartupPatch.Build(doc, RunMode.Repetitive, run, Mode.IC);
        var (bsp, _) = StartupPatch.Build(doc, RunMode.Repetitive, run, Mode.IC, boardSupport: true);
        Assert.DoesNotContain(old!, x => x.Address is >= H.KeyMap and < H.LedMap + H.LedColours);
        var table = PanelCompiler.Build(doc).Table!;
        Assert.Contains(bsp!, x => x.Address == H.KeyMap && x.Data == H.KeyWord(table.SlotOf("SW0"), true, false));
        Assert.Contains(bsp!, x => x.Address == H.KeyMap + 1 && x.Data == 0);                                   // SW1 not in use
        Assert.Contains(bsp!, x => x.Address == H.LedMap + 1 && x.Data == H.LedWord(table.SlotOf("S1"), true));    // LD4 g = x
        Assert.Contains(bsp!, x => x.Address == H.LedMap && x.Data == H.LedWord(table.SlotOf("S2"), true));        // LD4 r = 1 - x
        Assert.Equal(12, bsp!.Count - old!.Count);
    }
}