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

    [Fact]
    public void TheMax1000HasItsButtonAndEightOneColourLeds()
    {
        var doc = new PanelDocument { Profile = BoardProfile.Max1000 };
        Assert.Equal("BTN0", doc.Add(ElementType.Button, 0, 0).Name);
        Assert.Throws<PatchException>(() => doc.Add(ElementType.Button, 0, 0));      // one button: USER
        Assert.Throws<PatchException>(() => doc.Add(ElementType.Switch, 0, 0));      // no switches
        Assert.Throws<PatchException>(() => doc.Add(ElementType.Led, 0, 0));         // no RGB LED
        Assert.Equal("LED0", doc.Add(ElementType.Lamp, 0, 0).Name);
        Assert.Equal("LED7", doc.Add(ElementType.Lamp, 0, 0, "LED7").Name);
        Assert.Throws<PatchException>(() => doc.Add(ElementType.Lamp, 0, 0, "LED8"));
        Assert.Throws<PatchException>(() => new PanelDocument().Add(ElementType.Lamp, 0, 0));   // the Arty has none
        Assert.False(ElementType.Lamp.HasOutput);
        Assert.Equal(7, BoardSupport.ColourIndex(doc["LED7"], "in"));
        Assert.Equal(0, BoardSupport.KeyIndex(doc["BTN0"], BoardProfile.Max1000));
        Assert.Equal("USER", BoardSupport.Label("BTN0", BoardProfile.Max1000));
        Assert.Equal("BTN0", BoardSupport.Label("BTN0", BoardProfile.ArtyZ7));
        Assert.Equal("MAX1000", BoardSupport.BoardName(BoardProfile.Max1000));
        Assert.Equal((1, 8), (BoardProfile.Max1000.KeyMaps, BoardProfile.Max1000.LedMaps));
        Assert.Equal((6, 6), (BoardProfile.ArtyZ7.KeyMaps, BoardProfile.ArtyZ7.LedMaps));
    }

    [Fact]
    public void TheMax1000sMapsAndLedCodes()
    {
        // the button into a summer; G1 on LED2 (a slot of its own for the LED), the button on LED5
        var doc = new PanelDocument { Profile = BoardProfile.Max1000 };
        doc.Add(ElementType.Button, 0, 0).OffValue = -1;
        doc.Add(ElementType.Summer, 100, 0);
        doc.Add(ElementType.Generator, 0, 100);
        doc.Add(ElementType.Lamp, 200, 0, "LED2");
        doc.Add(ElementType.Lamp, 200, 100, "LED5");
        doc.Connect("BTN0", "S1", "in1");
        doc.Connect("G1", "LED2", "in");
        doc.Connect("BTN0", "LED5", "in");
        var (table, error) = PanelCompiler.Build(doc);
        Assert.True(table is not null, error);
        var w = BoardSupport.MapWrites(doc, table!, BoardProfile.Max1000);
        Assert.Equal(1 + 8, w.Count);
        Assert.Equal(new HardwareWrite(H.KeyMap, H.KeyWord(table!.SlotOf("BTN0"), true, true)), w[0]);
        Assert.Equal(new HardwareWrite(H.LedMap + 2, H.LedWord(table.SlotOf("G1"), true)), w[1 + 2]);
        Assert.Equal(new HardwareWrite(H.LedMap + 5, H.LedWord(table.SlotOf("BTN0"), true)), w[1 + 5]);
        Assert.All(w.Where((_, i) => i is not (0 or 3 or 6)), x => Assert.Equal(0UL, x.Data));
        Assert.Contains("LED2", Equations.Text(doc));

        // the MAX1000 keeps 8 bits of an LED's value and reads them twice
        var max = BoardProfile.Max1000;
        Assert.Equal(0xFFFF, max.LedCode(1 << 30));
        Assert.Equal(0x8080, max.LedCode(1 << 29));
        Assert.Equal(0, max.LedCode(-1));
        Assert.Equal(0x0101, max.LedCode(1 << 22));
        Assert.Equal(H.LedCode(1 << 29), BoardProfile.ArtyZ7.LedCode(1 << 29));
    }

    [Fact]
    public void TheHelloNamesTheBoard()
    {
        Assert.Same(BoardProfile.Max1000, new BoardInfo(BoardInfo.ExpectedId, 0x00010000, 100_000_000, 0x00010000, 1024, 2048, 1).Profile);
        Assert.Same(BoardProfile.ArtyZ7, new BoardInfo(BoardInfo.ExpectedId, 0x00030001, 200_000_000, 0x00010001, 4096, 60000).Profile);
    }
}