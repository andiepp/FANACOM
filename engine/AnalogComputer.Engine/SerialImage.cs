namespace AnalogComputer.Engine;

/// <summary>
/// The element table as the serial engine of the MAX 10 holds it (design 4.12): an element list in the
/// model's order and a term list, both in two banks. The engine works through the elements one after the
/// other with one arithmetic unit, so the order is the model's and no scheduler is needed. Every element
/// walks all its terms in every mode (an integrator's IC terms count in IC, its other terms in OP; HOLD
/// leaves integrators alone), so a frame's clocks are the same in every mode and the host knows them
/// exactly. The register map is the Arty's (<see cref="HardwareImage"/>) except for the table words.
/// </summary>
public static class SerialImage
{
    public const int Element = 0x1000;        // + bank*0x100 + element: see ElementWord
    public const int TermWords = 0x1800;      // + bank*0x100 + term: see TermWord
    public const int ElementCount = HardwareImage.PairCount;   // + bank: elements in the bank

    public const int MaxElements = 64;
    public const int MaxTerms = 256;
    public const int MaxSlots = 128;
    public const int Integrators = 8;
    public const int Generators = 2;
    public const int Functions = 2;
    public const int CaptureSamples = 1024;

    /// <summary>The MAX1000's accelerometer (design/max1000-accelerometer.md): axis k (AX, AY, AZ) at
    /// AccelMap + k ([7:0] slot, [8] on; read: [15:0] reading, [31:16] count), the chip at AccelControl
    /// (write: [1:0] full scale; read: [7:0] WHO_AM_I, [8] present, [9] running, [17:16] full scale).
    /// A board has it from logic version 1.1 (the hello's firmware field: the MAX1000 has no firmware).</summary>
    public const int AccelMap = 0xF060;
    public const int AccelControl = 0xF063;
    public const uint AccelVersion = 0x00010001;
    public const byte AccelWhoAmI = 0x33;

    /// <summary>The full scales the chip has, in g: code 0 … 3.</summary>
    public static readonly int[] AccelFullScales = [2, 4, 8, 16];

    public static ulong AccelWord(int slot, bool on) => (ulong)(uint)(slot & 0xFF) | (on ? 1UL << 8 : 0UL);

    /// <summary>The chip's code of a full scale in g (an unknown one: ±2 g).</summary>
    public static int AccelCode(int fullScaleG) => Math.Max(0, Array.IndexOf(AccelFullScales, fullScaleG));

    /// <summary>Clocks of an element besides its terms and its tail: the element word, the last term's value
    /// read, product (five clocks), rounding and sum.</summary>
    public const int ElementStart = 8;

    /// <summary>Clocks of a frame besides its elements: the start, the drain of the last result, the end, and
    /// the capture's reads after it (<see cref="CaptureClocks"/>), which the next frame waits for.</summary>
    public const int FrameOverhead = 14;

    /// <summary>Of the overhead, the clocks after the frame's end: not in the engine's ReadLastClocks.</summary>
    public const int CaptureClocks = 8;

    /// <summary>Clocks after an element's terms are summed until the next element starts: its unit's work and
    /// the value written (ac_serial.sv).</summary>
    public static int Tail(OpKind kind) => kind switch
    {
        OpKind.Summer or OpKind.Scale or OpKind.Comparator => 2,
        OpKind.Multiplier => 8,
        OpKind.Function => 11,
        OpKind.Integrator => 12,
        _ => 14,      // generator: no terms; its phase, wave and amplitude
    };

    /// <summary>The clocks one frame needs (the period at least): the same in IC, OP and HOLD.</summary>
    public static int FrameClocks(Table t) =>
        FrameOverhead + t.Entries.Sum(e => ElementStart + e.TermCount + Tail(e.Kind));

    /// <summary>An element: [6:0] output slot, [9:7] kind, [17:10] first term, [20:18] terms, [23:21] split, [26:24] unit.</summary>
    public static ulong ElementWord(TableEntry e, int unit) =>
        (ulong)(uint)(e.OutSlot & 0x7F) | ((ulong)e.Kind << 7) | ((ulong)(uint)(e.FirstTerm & 0xFF) << 10)
        | ((ulong)(uint)(e.TermCount & 7) << 18) | ((ulong)(uint)(e.SplitCount & 7) << 21) | ((ulong)(uint)(unit & 7) << 24);

    /// <summary>A term: [24:0] coefficient (Q5.20), [31:25] the value slot read.</summary>
    public static ulong TermWord(Term t) => ((ulong)t.Coefficient & 0x1FF_FFFF) | ((ulong)(uint)(t.Slot & 0x7F) << 25);

    /// <summary>Everything that describes the table, written into a bank (not yet switched to). The function
    /// tables have one bank: their points are written at once.</summary>
    public static List<HardwareWrite> Load(Table t, int bank)
    {
        if (t.SlotNames.Length > MaxSlots)
            throw new PatchException($"{t.SlotNames.Length} value slots; the engine has {MaxSlots}");
        if (t.Entries.Length > MaxElements)
            throw new PatchException($"{t.Entries.Length} elements in the table; the engine has {MaxElements}");
        if (t.Terms.Length > MaxTerms)
            throw new PatchException($"{t.Terms.Length} input terms; the engine has {MaxTerms}");
        if (t.Functions.Length > Functions)
            throw new PatchException($"{t.Functions.Length} function tables; the engine has {Functions}");
        if (t.Entries.Any(e => e.TermCount > 7))
            throw new PatchException("an element with more than 7 input terms");
        var units = HardwareImage.Units(t, Integrators, Generators);
        var w = new List<HardwareWrite>();
        for (int i = 0; i < t.Entries.Length; i++)
        {
            var e = t.Entries[i];
            w.Add(new(Element + bank * 0x100 + i, ElementWord(e, units[i])));
            if (e.Kind == OpKind.Integrator)
                w.Add(new(HardwareImage.Gain + bank * 16 + units[i], (ulong)t.Formats.IntegratorGain(e.TimeScale)));
        }
        for (int k = 0; k < t.Terms.Length; k++)
            w.Add(new(TermWords + bank * 0x100 + k, TermWord(t.Terms[k])));
        w.Add(new(ElementCount + bank, (ulong)t.Entries.Length));

        // generators: every unit gets its settings, unused ones stand still
        var gen = new GeneratorSpec?[Generators];
        for (int i = 0; i < t.Entries.Length; i++)
            if (t.Entries[i].Kind == OpKind.Generator)
                gen[units[i]] = t.Generators[t.Entries[i].FunctionIndex];
        for (int u = 0; u < Generators; u++)
        {
            var g = gen[u];
            int a = HardwareImage.Generator + bank * 16 + u * 4;
            w.Add(new(a, g is { } s ? (ulong)s.PhaseStep : 0));
            w.Add(new(a + 1, g is { } s1 ? (ulong)s1.AmplitudeCoefficient & 0x1FF_FFFF : 0));
            w.Add(new(a + 2, g is { } s2 ? (ulong)s2.Waveform : 0));
        }

        for (int fn = 0; fn < t.Functions.Length; fn++)
        {
            var q = t.Functions[fn].Quantize(t.Formats);
            for (int k = 0; k < q.Length; k++)
                w.Add(new(HardwareImage.Function + fn * 0x800 + k, (ulong)q[k] & 0xFFFF_FFFF));
        }
        return w;
    }

    /// <summary>New coefficients for the same table in a bank: the term words that changed.</summary>
    public static List<HardwareWrite> Coefficients(Table t, long[] coefficients, int bank)
    {
        var w = new List<HardwareWrite>();
        for (int k = 0; k < t.Terms.Length; k++)
            if (coefficients[k] != t.Terms[k].Coefficient)
                w.Add(new(TermWords + bank * 0x100 + k, TermWord(t.Terms[k] with { Coefficient = coefficients[k] })));
        return w;
    }

    public static string Describe(Table t) =>
        $"{t.Entries.Length} elements, {t.Terms.Length} terms; {FrameClocks(t)} clocks a frame on the serial engine";
}
