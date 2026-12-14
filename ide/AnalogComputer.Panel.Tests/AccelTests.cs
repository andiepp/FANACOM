using AnalogComputer.Engine;
using AnalogComputer.Panel;

namespace AnalogComputer.Panel.Tests;

/// <summary>The MAX1000's accelerometer (design/max1000-accelerometer.md): AX, AY, AZ as patch inputs.</summary>
public class AccelTests
{
    private static PanelDocument OnMax() => new() { Profile = BoardProfile.Max1000 };

    [Fact]
    public void TheAxesAreNamedByTheirAxisOnTheMax1000Only()
    {
        var doc = OnMax();
        Assert.Equal("AX", doc.Add(ElementType.Accel, 0, 0).Name);
        Assert.Equal("AZ", doc.Add(ElementType.Accel, 0, 0, "AZ").Name);
        Assert.Equal("AY", doc.Add(ElementType.Accel, 0, 0).Name);
        Assert.Throws<PatchException>(() => doc.Add(ElementType.Accel, 0, 0));            // three on the board
        Assert.Equal([0, 2, 1], doc.Elements.Select(e => e.Number));
        // an analog input keeps its names beside them: A0 … A7, never AX
        Assert.Equal("A0", doc.Add(ElementType.Input, 0, 0).Name);
        Assert.Null(ElementType.Input.NumberOf("AX"));
        Assert.Null(ElementType.Accel.NumberOf("A0"));
        Assert.Throws<PatchException>(() => doc.Add(ElementType.Input, 0, 0, "AX"));
        // the Arty has no accelerometer
        var arty = new PanelDocument();
        Assert.Equal(0, ElementType.Accel.Count(arty.Capacity));
        Assert.Throws<PatchException>(() => arty.Add(ElementType.Accel, 0, 0));
    }

    [Fact]
    public void AnAxisIsAnInputToTheEngineAndOnlyTheMax1000HasIt()
    {
        var doc = OnMax();
        doc.Add(ElementType.Accel, 0, 0);
        var i = doc.Add(ElementType.Integrator, 100, 0);
        doc.Connect("AX", i.Name, "in1");
        var (table, error) = PanelCompiler.Build(doc);
        Assert.Null(error);
        Assert.True(table!.HasSlot("AX"));
        // the same patch on the Arty: the machine has no AX
        doc.Profile = BoardProfile.ArtyZ7;
        Assert.Contains("too many", PanelCompiler.Build(doc).Error);
    }

    [Fact]
    public void TheMapsWriteEachAxisOfThePatchIntoItsSlot()
    {
        var doc = OnMax();
        doc.Add(ElementType.Accel, 0, 0, "AZ");
        doc.Add(ElementType.Accel, 0, 0, "AX");
        var s = doc.Add(ElementType.Summer, 100, 0);
        doc.Connect("AX", s.Name, "in1");
        doc.Connect("AZ", s.Name, "in2");
        var table = PanelCompiler.Build(doc).Table!;
        var axes = doc.Elements.Where(e => e.Kind == ElementKind.Accel).Select(e => (e.Name, e.Number)).ToList();
        var w = BoardSupport.AccelMaps(axes, table, BoardProfile.Max1000);
        Assert.Equal([0xF060, 0xF061, 0xF062], w.Select(x => x.Address));
        Assert.Equal(SerialImage.AccelWord(table.SlotOf("AX"), true), w[0].Data);
        Assert.Equal(0UL, w[1].Data);                                                     // AY is off
        Assert.Equal((ulong)table.SlotOf("AZ") | 0x100, w[2].Data);
        Assert.Empty(BoardSupport.AccelMaps(axes, table, BoardProfile.ArtyZ7));
    }

    [Fact]
    public void TheFullScaleIsThePatchsAndSaved()
    {
        var doc = OnMax();
        doc.Add(ElementType.Accel, 0, 0, "AY").Setting = -0.25;
        Assert.Equal(2, doc.Run.AccelFullScale);
        doc.Run.AccelFullScale = 8;
        var back = PanelFile.Parse(PanelFile.Serialize(doc));
        Assert.Equal(8, back.Run.AccelFullScale);
        Assert.Equal(-0.25, back["AY"].Setting);
        Assert.Equal(ElementKind.Accel, back["AY"].Kind);
        Assert.Equal([0, 1, 2, 3], SerialImage.AccelFullScales.Select(SerialImage.AccelCode));
        Assert.Contains("AY = a_y / 8 g", Equations.Text(doc));
        // a file without the setting: ±2 g; a full scale the chip does not have is refused
        Assert.Equal(2, PanelFile.Parse(PanelFile.Serialize(OnMax())).Run.AccelFullScale);
        doc.Run.AccelFullScale = 3;
        Assert.Throws<PatchException>(() => PanelFile.Parse(PanelFile.Serialize(doc)));
    }

    [Fact]
    public void TheAxesLiveInTheRacksFixedRow()
    {
        Assert.False(RackPlan.Modular(ElementKind.Accel));
        var doc = OnMax();
        doc.Rack = RackPlan.Starter();
        doc.Add(ElementType.Accel, 0, 0);
        Assert.Null(doc.Rack!.ModuleOf("AX"));
    }

    [Fact]
    public void TheTiltExampleRollsTheBallIntoTheWallItLeansTo()
    {
        var doc = ExampleLibrary.TiltTheBoard();
        Assert.Equal(BoardProfile.Max1000, doc.Profile);
        var table = PanelCompiler.Build(doc).Table!;
        var e = new AnalogComputer.Engine.Engine(table);
        e.SetInput("AX", 0.1);
        e.SetMode(Mode.IC);
        e.Step();
        e.SetMode(Mode.OP);
        double seconds(double s) => s / table.Formats.FrameSeconds;
        e.Step((long)seconds(10));
        // downhill (AX > 0: towards +x) into the right wall, where it settles: 0.8 and a little
        Assert.InRange(e.Read("I2"), 0.8, 0.85);
        Assert.InRange(e.Peak("I2"), 0.8, 0.95);
        Assert.False(e.AnyOverload);
        // tilted the other way, it rolls to the left wall
        e.SetInput("AX", -0.1);
        e.Step((long)seconds(10));
        Assert.InRange(e.Read("I2"), -0.85, -0.8);
        Assert.False(e.AnyOverload);
    }
}
