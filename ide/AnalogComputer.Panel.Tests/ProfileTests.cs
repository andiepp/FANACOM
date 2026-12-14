using AnalogComputer.Engine;
using AnalogComputer.Panel;
using Xunit.Abstractions;

namespace AnalogComputer.Panel.Tests;

using Engine = AnalogComputer.Engine.Engine;

/// <summary>The board profiles (design 4.12): the MAX1000's small machine on the serial engine.</summary>
public class ProfileTests(ITestOutputHelper output)
{
    private static PanelDocument OnMax(PanelDocument d)
    {
        d.Profile = BoardProfile.Max1000;
        return d;
    }

    [Fact]
    public void EveryExampleFitsTheSmallMachineInTwoMicroseconds()
    {
        foreach (var ex in ExampleLibrary.All)
        {
            var doc = OnMax(ex.Build());
            if (doc.Elements.Any(e => e.Type.Count(doc.Capacity) == 0))
            {
                // the Arty's own switches and LEDs: not on this board
                Assert.Contains("too many", PanelCompiler.Build(doc).Error);
                continue;
            }
            var (table, error) = PanelCompiler.Build(doc);
            Assert.True(table is not null, $"{ex.Title}: {error}");
            int clocks = BoardProfile.Max1000.FrameClocks(table!);
            output.WriteLine($"{ex.Title,-45} {table!.Formats.FrameSeconds * 1e6,3:0} µs  {clocks,4} clocks  {SerialImage.Describe(table)}");
            Assert.True(table.Formats.FrameSeconds == 2e-6, $"{ex.Title}: {clocks} clocks");
            Assert.Equal(SerialImage.FrameClocks(table), clocks);
        }
    }

    [Fact]
    public void TheSmallMachineIsSmaller()
    {
        var doc = OnMax(new PanelDocument());
        Assert.Equal(8, doc.Capacity.Integrators);
        for (int i = 0; i < 8; i++)
            doc.Add(ElementType.Integrator, 0, 60 * i);
        Assert.Throws<PatchException>(() => doc.Add(ElementType.Integrator, 0, 0));
        Assert.Equal(0, ElementType.Switch.Count(doc.Capacity));
        // the same patch with 9 integrators runs on the Arty, not on the MAX1000
        var big = new PanelDocument();
        for (int i = 0; i < 9; i++)
            big.Add(ElementType.Integrator, 0, 60 * i);
        Assert.NotNull(PanelCompiler.Build(big).Table);
        big.Profile = BoardProfile.Max1000;
        Assert.Contains("too many", PanelCompiler.Build(big).Error);
    }

    [Fact]
    public void LongerChainsGetLongerFrames()
    {
        // summers, then integrators in series: 7 + 1 + 3 and 7 + 1 + 8 clocks each on the serial engine
        PanelDocument Chain(int summers, int integrators)
        {
            var d = OnMax(new PanelDocument());
            d.Add(ElementType.Reference, 0, 0);
            string last = "R1";
            for (int i = 0; i < summers + integrators; i++)
            {
                var s = d.Add(i < summers ? ElementType.Summer : ElementType.Integrator, 100 + 60 * i, 0);
                d.Connect(last, s.Name, "in1");
                last = s.Name;
            }
            return d;
        }
        Assert.Equal(2e-6, PanelCompiler.Build(Chain(16, 0)).Table!.Formats.FrameSeconds);     // 180 clocks
        var t = PanelCompiler.Build(Chain(16, 8)).Table!;
        Assert.Equal(5e-6, t.Formats.FrameSeconds);                                               // 308 clocks
        Assert.Equal(500, BoardProfile.Max1000.PeriodClocks(t));
        Assert.Equal(SerialImage.FrameOverhead + 16 * (SerialImage.ElementStart + 1 + SerialImage.Tail(OpKind.Summer))
                     + 8 * (SerialImage.ElementStart + 1 + SerialImage.Tail(OpKind.Integrator)), SerialImage.FrameClocks(t));
    }

    [Fact]
    public void AGeneratorIsLimitedToATenthOfTheFrameRate()
    {
        var doc = OnMax(new PanelDocument());
        var g = doc.Add(ElementType.Generator, 0, 0);
        g.Setting = 1;
        g.Frequency = 40_000;
        var s = doc.Add(ElementType.Summer, 100, 0);
        doc.Connect(g.Name, s.Name, "in1");
        Assert.Equal(2e-6, PanelCompiler.Build(doc).Table!.Formats.FrameSeconds);     // 50 kHz at 2 µs
        Assert.Equal(10_000, BoardProfile.GeneratorLimit(Formats.Default with { FrameSeconds = 10e-6 }));
        Assert.Equal(50_000, BoardProfile.GeneratorLimit(Formats.Default));           // the Arty as before
    }

    [Fact]
    public void TheSerialImageHoldsTheTableInOrder()
    {
        var doc = OnMax(ExampleLibrary.DampedMassSpring());
        var t = PanelCompiler.Build(doc).Table!;
        var w = SerialImage.Load(t, 1);
        var elements = w.Where(x => x.Address >= SerialImage.Element + 0x100 && x.Address < SerialImage.Element + 0x200).ToList();
        Assert.Equal(t.Entries.Length, elements.Count);
        var units = HardwareImage.Units(t, SerialImage.Integrators, SerialImage.Generators);
        for (int i = 0; i < t.Entries.Length; i++)
        {
            ulong e = elements[i].Data;
            var entry = t.Entries[i];
            Assert.Equal(entry.OutSlot, (int)(e & 0x7F));
            Assert.Equal((int)entry.Kind, (int)(e >> 7 & 7));
            Assert.Equal(entry.FirstTerm, (int)(e >> 10 & 0xFF));
            Assert.Equal(entry.TermCount, (int)(e >> 18 & 7));
            Assert.Equal(entry.SplitCount, (int)(e >> 21 & 7));
            Assert.Equal(units[i], (int)(e >> 24 & 7));
        }
        var terms = w.Where(x => x.Address >= SerialImage.TermWords + 0x100 && x.Address < SerialImage.TermWords + 0x200).ToList();
        Assert.Equal(t.Terms.Length, terms.Count);
        Assert.All(terms.Select((x, k) => (x, k)), p =>
            Assert.Equal(SerialImage.TermWord(t.Terms[p.k]), p.x.Data));
        Assert.Contains(w, x => x.Address == SerialImage.ElementCount + 1 && x.Data == (ulong)t.Entries.Length);
        // a turned potentiometer: only the changed term words
        doc["P2"].Setting = 0.3;
        var fresh = PanelCompiler.Build(doc).Table!;
        var changed = SerialImage.Coefficients(t, [.. fresh.Terms.Select(x => x.Coefficient)], 0);
        Assert.NotEmpty(changed);
        Assert.All(changed, x => Assert.InRange(x.Address, SerialImage.TermWords, SerialImage.TermWords + 0xFF));
    }

    [Fact]
    public void TheModelRunsTheSmallMachineAtItsFrame()
    {
        // the harmonic oscillator at 1 Hz on the MAX1000's frame: still 0.8 after one period
        var doc = OnMax(ExampleLibrary.HarmonicOscillator());
        var t = PanelCompiler.Build(doc).Table!;
        var e = new Engine(t);
        e.SetMode(Mode.IC);
        e.Step();
        e.SetMode(Mode.OP);
        e.Step((long)Math.Round(1.0 / t.Formats.FrameSeconds));
        Assert.Equal(0.8, e.Read("S1"), 3);
    }
}
