namespace AnalogComputer.Engine;

/// <summary>One write into the FPGA engine's register space (design 4.8): a word address and up to 64 data bits.</summary>
public readonly record struct HardwareWrite(int Address, ulong Data);

/// <summary>
/// The element table as the FPGA engine holds it (design 4.8), built from a <see cref="Table"/>, and the
/// engine's register map. The engine works through a stream of term pairs: every element starts on a
/// pair of its own, so two lanes always work on the same element. Each word of a pair is one input term
/// (value slot × coefficient) with a class: used in every mode, only in IC (an integrator's initial
/// condition) or only in OP (an integrator's inputs).
/// </summary>
public static class HardwareImage
{
    // ---- write addresses (64-bit data words) ----
    public const int Value = 0x0000;          // + slot: a value slot (inputs, references), Q2.30
    public const int Mode = 0x0100;           // 0 IC, 1 OP, 2 HOLD: by hand, stops the sequencer
    public const int IcFrames = 0x0101;
    public const int OpFrames = 0x0102;
    public const int Start = 0x0103;          // 1 repetitive, 2 single run
    public const int Period = 0x0104;         // clocks per frame; 0: frames only on Step
    public const int Step = 0x0105;           // adds frames to compute (Period 0)
    public const int Bank = 0x0106;           // switch to this table bank at the next frame
    public const int ClearStates = 0x0107;    // bits 0..15 integrators, 16..19 generators: state 0
    public const int PairCount = 0x0108;      // + bank
    public const int CaptureSlots = 0x010A;   // the capture's four channels: slot of A in [7:0], B [15:8], C [23:16], D [31:24]
    public const int CaptureDecimation = 0x010B;   // OP frames per sample (1 or more)
    public const int CaptureLength = 0x010C;  // samples per channel, 1 .. CaptureSamples
    public const int CaptureArm = 0x010D;     // 0 stop, 1 at the next run start, 2 at the next OP frame, 3 when A rises through 0
    public const int CaptureTimeout = 0x010E; // mode 3: start anyway after this many OP frames (0: wait)
    public const int Gain = 0x0200;          // + bank*16 + integrator: k0·h·2^50 (44 bits)
    public const int Generator = 0x0240;      // + bank*16 + generator*4 + {0 phase step, 1 amplitude, 2 waveform}
    public const int Word0 = 0x1000;          // + bank*0x200 + pair
    public const int Word1 = 0x1400;
    public const int Info = 0x1800;
    public const int Function = 0x4000;       // + bank*0x2000 + table*0x800 + point (0..1024)

    // ---- read addresses ----
    public const int ReadValue = 0x0000;      // + slot
    public const int ReadPeak = 0x0100;       // + slot
    public const int ReadOverload = 0x0200;   // + word: 32 slots each
    public const int ReadStatus = 0x0300;     // [1:0] mode of the last frame, [2] any overload, [3] bank, [4] idle
    public const int ReadFrames = 0x0301;
    public const int ReadRunFrames = 0x0302;
    public const int ReadLastClocks = 0x0303;
    public const int ReadMaxClocks = 0x0304;
    public const int ReadLate = 0x0305;
    public const int ReadCaptureStatus = 0x0306;   // [12:0] samples taken, [17:16] 0 off, 1 armed, 2 running, 3 done, [18] the timeout started it
    public const int ReadCaptureTrigger = 0x0307;  // run frames (OP frames of the run) at the first sample
    public const int ReadCapture = 0x8000;    // + channel*0x1000 + sample, Q2.30

    public const int CaptureSamples = 4096;
    public const int ReadState = 0x0310;      // + integrator
    public const int ReadPhase = 0x0320;      // + generator

    // ---- the outside world (design 4.10): the board's wrapper answers these, from wrapper version 2 ----
    public const uint OutsideWorldVersion = 0x00020000;
    public const int InputMap = 0xF000;       // + input (A0..A8): [7:0] slot, [8] on, [31:16] zero code; read: [15:0] result, [31:16] count
    public const int PinMap = 0xF010;         // + pin (IO4..IO7): [7:0] comparator output slot, [8] on; read: also [16] the pin
    public const int ReadDac = 0xF020;        // + channel (A..D on IO0..IO3): [15:0] output code
    public const int AnalogInputs = 9;
    public const int ComparatorPins = 4;
    public const int ZeroCode = 0x8000;       // the XADC result that is 0 MU (mid-range)
    public const int ZeroSlot = MaxSlots - 1; // kept at 0 by the IDE: the channel slot of a scope channel that is off (its output at 0 MU)

    public static ulong InputWord(int slot, bool on, int zero = ZeroCode) =>
        (ulong)(uint)(slot & 0xFF) | (on ? 1UL << 8 : 0UL) | ((ulong)(uint)(zero & 0xFFFF) << 16);

    public static ulong PinWord(int slot, bool on) => (ulong)(uint)(slot & 0xFF) | (on ? 1UL << 8 : 0UL);

    /// <summary>An XADC result as the wrapper writes it into an input's slot: clamp(result - zero, ±40960) · 2^15 (Q2.30).</summary>
    public static long InputValue(int result, int zero = ZeroCode) => Math.Clamp(result - zero, -40960, 40960) * 32768L;

    /// <summary>A DAC output code as the wrapper makes it: value × 0.80078 (shift-adds), -1.25..+1.25 MU on 1..65535.</summary>
    public static int DacCode(int value)
    {
        long x = value;
        long s = (x - (x >> 2)) + ((x >> 4) - (x >> 6)) + (x >> 8);
        long q = s >> 15;
        return q > 32767 ? 65535 : q < -32767 ? 1 : (int)(q + 32768);
    }

    // ---- the board support package (design 6.11): wrapper version 3.1 ----
    public const uint BoardSupportVersion = 0x00030001;
    public const int KeyMap = 0xF040;         // + k (SW0, SW1, BTN0..BTN3): [7:0] slot, [8] on, [9] off value -1; read: also [16] the pin
    public const int LedMap = 0xF050;         // + j (LD4 r, g, b, LD5 r, g, b): [7:0] slot shown, [8] on; read: [31:16] its code
    public const int Keys = 6;
    public const int LedColours = 6;

    public static ulong KeyWord(int slot, bool on, bool offNegative) =>
        (ulong)(uint)(slot & 0xFF) | (on ? 1UL << 8 : 0UL) | (offNegative ? 1UL << 9 : 0UL);

    public static ulong LedWord(int slot, bool on) => (ulong)(uint)(slot & 0xFF) | (on ? 1UL << 8 : 0UL);

    /// <summary>An LED colour's code as the wrapper keeps it from a Q2.30 value: 0 below 0, 65535 from 1 MU.</summary>
    public static int LedCode(int value) => value < 0 ? 0 : value >= 1 << 30 ? 65535 : value >> 14;

    // ---- the stream (design 4.11): wrapper version 3, firmware 1.1 ----
    public const uint StreamVersion = 0x00030000;
    public const uint StreamFirmware = 0x00010001;
    public const int Stream = 0xF030;         // write: decimation (OP frames per sample, 0 off), empties the FIFO; read: [12:0] count, [31:16] lost
    public const int StreamSample = 0xF031;   // read: the oldest sample, A [15:0], B [31:16], high word C, D
    public const int StreamFifo = 2048;

    /// <summary>Samples a second the IDE streams at most (four channels of 16 bits: 320 KB/s of the 400 KB/s at 4 Mbaud).</summary>
    public const int StreamMaxRate = 40_000;

    /// <summary>A stream sample as the wrapper takes it from a Q2.30 value: its top 16 bits (1 MU = 16,384).</summary>
    public static short StreamCode(int value) => (short)(value >> 16);

    public const int MaxPairs = 512;
    public const int MaxSlots = 256;
    public const int Integrators = 16;
    public const int Generators = 4;
    public const int Functions = 4;

    /// <summary>The engine's clock in the design: 200 MHz, so a 1 µs frame has 200 clocks.</summary>
    public const int ClocksPerFrame = 200;

    /// <summary>Clocks of a frame besides issuing and waiting: start, fetch, writeback, peak update, end (RTL).</summary>
    public const int FrameOverhead = 10;

    /// <summary>The frames a patch can get (design D8): 1 µs when its clocks fit, else 2 µs.</summary>
    public static readonly double[] FrameChoices = [1e-6, 2e-6];

    /// <summary>The engine's clock frequency.</summary>
    public const double ClockHz = 200e6;

    /// <summary>The frame's clocks, as the engine needs them for this table (scheduled order).</summary>
    public static int FrameClocks(Table t)
    {
        Schedule(t, out int clocks);
        return clocks;
    }

    /// <summary>The clocks of the table's frame: the value of the Period register.</summary>
    public static int PeriodClocks(Table t) => (int)Math.Round(t.Formats.FrameSeconds * ClockHz);

    private const int ClassAll = 0, ClassIc = 1, ClassOp = 2;

    /// <summary>A term word: [24:0] coefficient, [32:25] slot, [33] valid, [35:34] class.</summary>
    public static ulong TermWord(Term t, int cls) =>
        ((ulong)t.Coefficient & 0x1FF_FFFF) | ((ulong)t.Slot << 25) | (1UL << 33) | ((ulong)cls << 34);

    /// <summary>A pair's element: [3:0] unit, [11:4] output slot, [14:12] kind, [15] last pair, [16] first pair.</summary>
    public static ulong InfoWord(TableEntry e, int unit, bool first, bool last) =>
        (uint)unit | ((ulong)(uint)e.OutSlot << 4) | ((ulong)e.Kind << 12) | (last ? 1UL << 15 : 0) | (first ? 1UL << 16 : 0);

    /// <summary>The physical integrator or generator of an entry (I1 → 0, G2 → 1), as the state lives in the machine's units.</summary>
    public static int[] Units(Table t) => Units(t, Integrators, Generators);

    /// <summary>The units of a machine with the given numbers of integrators and generators.</summary>
    public static int[] Units(Table t, int integrators, int generators)
    {
        var units = new int[t.Entries.Length];
        foreach (var (kind, prefix, count) in new[] { (OpKind.Integrator, "I", integrators), (OpKind.Generator, "G", generators) })
        {
            var used = new HashSet<int>();
            var later = new List<int>();
            for (int i = 0; i < t.Entries.Length; i++)
            {
                if (t.Entries[i].Kind != kind)
                    continue;
                string n = t.Entries[i].Name;
                if (n.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(n.AsSpan(prefix.Length), out int k)
                    && k >= 1 && k <= count && used.Add(k - 1))
                    units[i] = k - 1;
                else
                    later.Add(i);
            }
            foreach (int i in later)
            {
                int u = Enumerable.Range(0, count).FirstOrDefault(x => !used.Contains(x), -1);
                if (u < 0)
                    throw new PatchException($"more than {count} {kind}s");
                used.Add(u);
                units[i] = u;
            }
        }
        for (int i = 0; i < t.Entries.Length; i++)
            if (t.Entries[i].Kind == OpKind.Function)
                units[i] = t.Entries[i].FunctionIndex;
        return units;
    }

    /// <summary>The term pairs of an entry: its words with their class, two to a pair (at least one pair).</summary>
    private static IEnumerable<(ulong W0, ulong W1)> PairsOf(Table t, TableEntry e)
    {
        var words = new List<ulong>();
        for (int k = 0; k < e.TermCount; k++)
        {
            int cls = e.Kind == OpKind.Integrator ? (k < e.SplitCount ? ClassIc : ClassOp) : ClassAll;
            words.Add(TermWord(t.Terms[e.FirstTerm + k], cls));
        }
        if (words.Count == 0)
            words.Add(0);
        for (int k = 0; k < words.Count; k += 2)
            yield return (words[k], k + 1 < words.Count ? words[k + 1] : 0);
    }

    /// <summary>Pairs the table needs: its clocks per frame without waits.</summary>
    public static int Pairs(Table t) => t.Entries.Sum(e => PairsOf(t, e).Count());

    /// <summary>Clocks from issuing an element's last pair until an element that reads its result can issue (RTL T + 4).</summary>
    public static int Latency(OpKind kind) => kind switch
    {
        OpKind.Summer or OpKind.Scale or OpKind.Comparator => 7 + 4,
        OpKind.Generator => 18 + 4,
        _ => 15 + 4,
    };

    /// <summary>
    /// The order the engine works through the entries. Any order gives the model's results as long as
    /// an element that reads a slot's new value comes after its writer, and one that reads the old value
    /// (a feedback in the table order) comes before it; the engine itself waits for results that are not
    /// ready yet. Within those rules a list scheduler fills the waits with independent elements.
    /// </summary>
    public static int[] Schedule(Table t, out int clocks)
    {
        int n = t.Entries.Length;
        var writer = new Dictionary<int, int>();
        for (int i = 0; i < n; i++)
            writer[t.Entries[i].OutSlot] = i;
        var before = new List<int>[n];     // must be issued earlier (order only)
        var waitFor = new List<int>[n];    // must be issued earlier and finished (latency)
        for (int i = 0; i < n; i++)
        {
            before[i] = [];
            waitFor[i] = [];
        }
        for (int f = 0; f < n; f++)
        {
            var e = t.Entries[f];
            for (int k = e.FirstTerm; k < e.FirstTerm + e.TermCount; k++)
            {
                if (!writer.TryGetValue(t.Terms[k].Slot, out int w) || w == f)
                    continue;
                if (w < f)
                    waitFor[f].Add(w);        // reads the new value
                else
                    before[w].Add(f);         // reads the old value: the writer waits for the reader
            }
        }
        int[] pairs = [.. t.Entries.Select(e => PairsOf(t, e).Count())];

        // priority: the longest chain of latencies from an element to the end of the frame
        var users = new List<int>[n];
        for (int i = 0; i < n; i++)
            users[i] = [];
        for (int f = 0; f < n; f++)
            foreach (int w in waitFor[f])
                users[w].Add(f);
        var level = new int[n];
        for (int i = n - 1; i >= 0; i--)
            level[i] = pairs[i] + Latency(t.Entries[i].Kind) + users[i].Select(u => level[u]).DefaultIfEmpty(0).Max();

        var order = new List<int>(n);
        var issued = new bool[n];
        var done = new int[n];             // clock from which users may issue
        int clock = 0;
        for (int step = 0; step < n; step++)
        {
            int best = -1, bestStart = int.MaxValue;
            for (int i = 0; i < n; i++)
            {
                if (issued[i] || before[i].Any(x => !issued[x]) || waitFor[i].Any(x => !issued[x]))
                    continue;
                int start = Math.Max(clock, waitFor[i].Select(x => done[x]).DefaultIfEmpty(0).Max());
                if (start < bestStart || (start == bestStart && level[i] > level[best]))
                {
                    best = i;
                    bestStart = start;
                }
            }
            issued[best] = true;
            order.Add(best);
            clock = bestStart + pairs[best];
            done[best] = clock - 1 + Latency(t.Entries[best].Kind);
        }
        clocks = Enumerable.Range(0, n).Select(i => done[i]).DefaultIfEmpty(0).Max() + FrameOverhead;
        return [.. order];
    }

    /// <summary>The frame's clocks if the entries were worked through in table order (for comparison).</summary>
    public static int ClocksInTableOrder(Table t)
    {
        int n = t.Entries.Length, clock = 0, end = 0;
        var done = new Dictionary<int, int>();
        for (int i = 0; i < n; i++)
        {
            var e = t.Entries[i];
            int start = clock;
            for (int k = e.FirstTerm; k < e.FirstTerm + e.TermCount; k++)
                if (done.TryGetValue(t.Terms[k].Slot, out int d))
                    start = Math.Max(start, d);
            clock = start + PairsOf(t, e).Count();
            done[e.OutSlot] = clock - 1 + Latency(e.Kind);
            end = Math.Max(end, done[e.OutSlot]);
        }
        return end + FrameOverhead;
    }

    /// <summary>Everything that describes the table, written into a bank (not yet switched to).</summary>
    public static List<HardwareWrite> Load(Table t, int bank) => Load(t, bank, scheduled: true);

    public static List<HardwareWrite> Load(Table t, int bank, bool scheduled)
    {
        if (t.SlotNames.Length > MaxSlots)
            throw new PatchException($"{t.SlotNames.Length} value slots; the engine has {MaxSlots}");
        if (t.Functions.Length > Functions)
            throw new PatchException($"{t.Functions.Length} function tables; the engine has {Functions}");
        var units = Units(t);
        var w = new List<HardwareWrite>();
        int p = 0;
        int[] order = scheduled ? Schedule(t, out _) : [.. Enumerable.Range(0, t.Entries.Length)];
        foreach (int i in order)
        {
            var e = t.Entries[i];
            var pairs = PairsOf(t, e).ToList();
            for (int k = 0; k < pairs.Count; k++, p++)
            {
                if (p >= MaxPairs)
                    throw new PatchException($"the table needs more than {MaxPairs} term pairs");
                int a = bank * 0x200 + p;
                w.Add(new(Word0 + a, pairs[k].W0));
                w.Add(new(Word1 + a, pairs[k].W1));
                w.Add(new(Info + a, InfoWord(e, units[i], k == 0, k == pairs.Count - 1)));
            }
            if (e.Kind == OpKind.Integrator)
                w.Add(new(Gain + bank * 16 + units[i], (ulong)t.Formats.IntegratorGain(e.TimeScale)));
        }
        w.Add(new(PairCount + bank, (ulong)p));

        // generators: every unit gets its settings, unused ones stand still
        var gen = new GeneratorSpec?[Generators];
        for (int i = 0; i < t.Entries.Length; i++)
            if (t.Entries[i].Kind == OpKind.Generator)
                gen[units[i]] = t.Generators[t.Entries[i].FunctionIndex];
        for (int u = 0; u < Generators; u++)
        {
            var g = gen[u];
            int a = Generator + bank * 16 + u * 4;
            w.Add(new(a, g is { } s ? (ulong)s.PhaseStep : 0));
            w.Add(new(a + 1, g is { } s1 ? (ulong)s1.AmplitudeCoefficient & 0x1FF_FFFF : 0));
            w.Add(new(a + 2, g is { } s2 ? (ulong)s2.Waveform : 0));
        }

        for (int fn = 0; fn < t.Functions.Length; fn++)
        {
            var q = t.Functions[fn].Quantize(t.Formats);
            for (int k = 0; k < q.Length; k++)
                w.Add(new(Function + bank * 0x2000 + fn * 0x800 + k, (ulong)q[k] & 0xFFFF_FFFF));
        }
        return w;
    }

    /// <summary>The value slots as a new table starts: zero, references at ±1 (the model's Install without carry-over).</summary>
    public static List<HardwareWrite> InitialValues(Table t)
    {
        var w = new List<HardwareWrite>();
        var constants = t.Constants.ToDictionary(c => c.Slot, c => c.Value);
        for (int s = 0; s < t.SlotNames.Length; s++)
            w.Add(new(Value + s, (ulong)(constants.TryGetValue(s, out long v) ? v : 0) & 0xFFFF_FFFF));
        return w;
    }

    /// <summary>New coefficients for the same table in a bank: the term words rewritten (a turned potentiometer).</summary>
    public static List<HardwareWrite> Coefficients(Table t, long[] coefficients, int bank)
    {
        var terms = (Term[])t.Terms.Clone();
        for (int i = 0; i < terms.Length; i++)
            terms[i] = terms[i] with { Coefficient = coefficients[i] };
        var changed = new Table(t.Formats, t.Entries, terms, t.SlotNames, t.Constants, t.Functions, t.Inputs, t.Generators);
        var mine = Load(t, bank);
        return [.. Load(changed, bank).Where((x, i) => x != mine[i] && x.Address >= Word0 && x.Address < Info)];
    }

    /// <summary>Clocks one frame needs at least (one pair a clock); waits for results come on top.</summary>
    public static string Describe(Table t)
    {
        Schedule(t, out int clocks);
        return $"{t.Entries.Length} elements, {t.Terms.Length} terms, {Pairs(t)} pairs; " +
               $"about {ClocksInTableOrder(t)} clocks in table order, {clocks} scheduled";
    }
}
