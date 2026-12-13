using AnalogComputer.Engine;
using H = AnalogComputer.Engine.HardwareImage;

namespace AnalogComputer.Panel;

/// <summary>
/// The startup patch (design 4.11): the engine writes that load a patch on a freshly reset engine and set
/// it running as it runs now, so the board's ARM program can replay them from its flash at power-up.
/// The table, initial values, the analog inputs and comparator pins (4.10), the outputs' channels (the
/// scope's channels A..D), the switches, buttons and LEDs on a board with the package (6.11), the frame
/// period, then REP or a single run with their IC and OP times, or a mode set by hand.
/// </summary>
public static class StartupPatch
{
    public static (List<HardwareWrite>? Writes, string? Error) Build(PanelDocument doc, RunMode runMode, RunSettings run, Mode manual, bool boardSupport = false)
    {
        var (table, error) = PanelCompiler.Build(doc);
        if (table is null)
            return (null, error ?? "the patch does not build");
        var w = new List<HardwareWrite>();
        w.AddRange(H.Load(table, 0));
        w.AddRange(H.InitialValues(table));
        w.Add(new(H.ClearStates, 0xFFFFF));
        w.Add(new(H.Bank, 0));
        for (int n = 0; n < H.AnalogInputs; n++)
            w.Add(new(H.InputMap + n, table.HasSlot($"A{n}") ? H.InputWord(table.SlotOf($"A{n}"), true) : 0));
        for (int k = 0; k < H.ComparatorPins; k++)
            w.Add(new(H.PinMap + k, table.HasSlot($"C{k + 1}") ? H.PinWord(table.SlotOf($"C{k + 1}"), true) : 0));
        if (boardSupport)
            w.AddRange(BoardSupport.MapWrites(doc, table));
        // the outputs IO0..IO3 follow the capture's channel slots; a channel that is off reads a slot kept at 0
        int zero = table.SlotNames.Length < H.MaxSlots ? H.ZeroSlot : 0;
        w.Add(new(H.Value + zero, 0));
        long slots = 0;
        for (int ch = 0; ch < 4; ch++)
        {
            int s = doc.Scope.Channels[ch] is { } name && table.HasSlot(name) ? table.SlotOf(name) : zero;
            slots |= (long)s << (8 * ch);
        }
        w.Add(new(H.CaptureSlots, (ulong)slots));
        w.Add(new(H.Period, (ulong)H.PeriodClocks(table)));
        double rate = table.Formats.FrameRate;
        if (runMode == RunMode.Manual)
            w.Add(new(H.Mode, (ulong)manual));
        else
        {
            long ic = Math.Max(1, (long)Math.Round(run.IcSeconds * rate));
            long op = Math.Max(1, (long)Math.Round(run.OpSeconds * rate));
            w.Add(new(H.IcFrames, (ulong)ic));
            w.Add(new(H.OpFrames, (ulong)op));
            w.Add(new(H.Start, runMode == RunMode.Repetitive ? 1UL : 2UL));
        }
        return (w, null);
    }

    /// <summary>A few words on what the patch does at power-up, for the IDE's message.</summary>
    public static string Describe(RunMode runMode, RunSettings run, Mode manual) => runMode switch
    {
        RunMode.Repetitive => $"REP, IC {Seconds(run.IcSeconds)}, OP {Seconds(run.OpSeconds)}",
        RunMode.Single => $"a single run, IC {Seconds(run.IcSeconds)}, OP {Seconds(run.OpSeconds)}",
        _ => manual.ToString(),
    };

    private static string Seconds(double s) => s >= 1 ? $"{s:0.###} s" : $"{s * 1000:0.###} ms";
}
