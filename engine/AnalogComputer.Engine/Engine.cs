namespace AnalogComputer.Engine;

/// <summary>The machine's modes (design 4.5).</summary>
public enum Mode { IC, OP, HOLD }

/// <summary>How the integrators step (decision D6, design 4.3).</summary>
public enum Integration
{
    /// <summary>All integrators update at the end of the frame from the frame's values.</summary>
    Euler,
    /// <summary>Each integrator updates in table order; elements after it read its new output.</summary>
    SemiImplicit,
    /// <summary>Predictor and corrector: two passes per frame, second order.</summary>
    Heun,
}

/// <summary>
/// The bit-exact model of the FPGA engine: it works through the element table once per frame,
/// in fixed point (design section 4). Every rounding and limit here is what the RTL must do.
/// </summary>
public sealed class Engine
{
    private Table table;
    private Table? pending;
    private readonly Integration method;
    private Formats f;                 // the frame may change with a new table (design D8)
    private readonly int vf, cf, stateShift;
    private readonly long one, limit, stateOne, stateLimit, coefHalf, valueHalf, stateHalf, gainHalf;

    private TableEntry[] entries = [];
    private Term[] terms = [];
    private long[] values = [];
    private long[] state = [];      // per entry; used by integrators
    private long[] increment = [];  // per entry; Euler and Heun
    private long[] gain = [];       // per entry; integrators
    private long[][] functions = [];
    private GeneratorSpec[] generators = [];
    private int[] generatorEntries = [];          // entry indices of the generators (usually none)
    private readonly long[] sine;                 // one period, 1024 intervals, value format
    private const long PhaseMask = (1L << Formats.PhaseBits) - 1;
    private const long HalfPeriod = 1L << (Formats.PhaseBits - 1);
    private bool[] overload = [];   // per slot, sticky until the next run starts
    private long[] peak = [];       // per slot, largest |y| of the run

    private enum Sequence { None, Repetitive, Single }
    private Sequence sequence;
    private Mode phase;
    private long phaseLeft, icFrames, opFrames;
    private Mode requested = Mode.IC;

    public Engine(Table table, Integration method = Integration.SemiImplicit)
    {
        this.table = table;
        this.method = method;
        f = table.Formats;
        vf = f.ValueFrac;
        cf = f.CoefFrac;
        stateShift = f.StateFrac - f.ValueFrac;
        one = f.One;
        limit = f.Limit;
        stateOne = f.StateOne;
        stateLimit = f.StateLimit;
        coefHalf = 1L << (cf - 1);
        valueHalf = 1L << (vf - 1);
        stateHalf = 1L << (stateShift - 1);
        gainHalf = 1L << (Formats.GainShift - 1);
        sine = SineTable(f);
        Install(table, carryOver: false);
    }

    /// <summary>One period of the generators' sine, 1024 intervals (1025 points) in value format: the FPGA's ROM.</summary>
    public static long[] SineTable(Formats f) =>
        [.. Enumerable.Range(0, 1025).Select(k => f.ToValue(Math.Sin(2 * Math.PI * k / 1024)))];

    // ---- raw access for the RTL testbench (design 7) -------------------------------------------

    public long RawValue(int slot) => values[slot];
    public long RawPeak(int slot) => peak[slot];

    /// <summary>An integrator's state (Q2.46) or a generator's phase (48 bits), by element name.</summary>
    public long RawState(string name)
    {
        for (int i = 0; i < entries.Length; i++)
            if (entries[i].Name == name)
                return state[i];
        throw new PatchException($"{name} is not in the table");
    }

    public Table Table => table;
    public Integration Method => method;

    /// <summary>The mode of the last frame.</summary>
    public Mode Mode { get; private set; } = Mode.IC;

    /// <summary>Frames computed so far.</summary>
    public long Frames { get; private set; }

    /// <summary>Frames in OP since the run started.</summary>
    public long RunFrames { get; private set; }

    /// <summary>Time since the run started (OP frames x h), in seconds.</summary>
    public double RunTime => RunFrames * f.FrameSeconds;

    /// <summary>A new table (a changed patch); the engine switches to it at the next frame boundary.</summary>
    public void Load(Table next)
    {
        if (next.Formats with { FrameSeconds = f.FrameSeconds } != f)
            throw new PatchException("the new table has other number formats");
        pending = next;
    }

    /// <summary>A new table waits for the next frame boundary.</summary>
    public bool LoadPending => pending is not null;

    /// <summary>New coefficients for the same table structure (a turned potentiometer): live from the next frame.</summary>
    public void SetCoefficients(long[] coefficients)
    {
        if (coefficients.Length != terms.Length)
            throw new PatchException("coefficient count does not match the table");
        for (int i = 0; i < terms.Length; i++)
            terms[i] = terms[i] with { Coefficient = coefficients[i] };
    }

    /// <summary>Stop the sequencer and switch the mode by hand.</summary>
    public void SetMode(Mode mode)
    {
        sequence = Sequence.None;
        requested = mode;
    }

    /// <summary>Repetitive operation: IC for icFrames, OP for opFrames, again and again.</summary>
    public void StartRepetitive(long icFrameCount, long opFrameCount) =>
        StartSequence(Sequence.Repetitive, icFrameCount, opFrameCount);

    /// <summary>One run: IC, OP for opFrames, then HOLD.</summary>
    public void StartSingle(long icFrameCount, long opFrameCount) =>
        StartSequence(Sequence.Single, icFrameCount, opFrameCount);

    private void StartSequence(Sequence s, long ic, long op)
    {
        if (ic < 1 || op < 1)
            throw new ArgumentOutOfRangeException(nameof(ic), "IC and OP need at least one frame each");
        sequence = s;
        icFrames = ic;
        opFrames = op;
        phase = Mode.IC;
        phaseLeft = ic;
    }

    /// <summary>An analog input (XADC channel) in machine units.</summary>
    public void SetInput(string name, double machineUnits) =>
        values[table.SlotOf(name)] = Math.Clamp(f.ToValue(machineUnits), -limit, limit);

    public long ReadRaw(string name) => values[table.SlotOf(name)];
    public double Read(string name) => f.ToMachineUnits(values[table.SlotOf(name)]);
    public bool Overloaded(string name) => overload[table.SlotOf(name)];
    public double Peak(string name) => f.ToMachineUnits(peak[table.SlotOf(name)]);

    /// <summary>Value of a slot of the current table, in machine units.</summary>
    public double ReadSlot(int slot) => f.ToMachineUnits(values[slot]);

    public bool OverloadedSlot(int slot) => overload[slot];

    public double PeakSlot(int slot) => f.ToMachineUnits(peak[slot]);

    /// <summary>Some element overloaded since the run started.</summary>
    public bool AnyOverload { get; private set; }

    /// <summary>Copies values, overload lamps and peaks of all slots (for a display).</summary>
    public void CopyState(double[] valuesOut, bool[] overloadOut, double[] peakOut)
    {
        for (int i = 0; i < values.Length; i++)
        {
            valuesOut[i] = f.ToMachineUnits(values[i]);
            overloadOut[i] = overload[i];
            peakOut[i] = f.ToMachineUnits(peak[i]);
        }
    }

    public IEnumerable<string> OverloadedElements =>
        table.SlotNames.Where((_, i) => overload[i]);

    public void Step(long frames = 1)
    {
        for (long n = 0; n < frames; n++)
            Frame();
    }

    private void Frame()
    {
        if (pending is not null)
        {
            Install(pending, carryOver: true);
            pending = null;
        }

        var m = NextMode();
        if (m == Mode.OP && Mode != Mode.OP && Mode != Mode.HOLD)
        {
            // a new run starts: overload lamps and peaks show this run only
            Array.Clear(overload);
            Array.Clear(peak);
            AnyOverload = false;
            RunFrames = 0;
        }
        Mode = m;
        switch (m)
        {
            case Mode.IC:
                PassIC();
                break;
            case Mode.HOLD:
                PassAlgebraic();
                break;
            default:
                AdvanceGenerators();
                switch (method)
                {
                    case Integration.Euler: PassEuler(); break;
                    case Integration.SemiImplicit: PassSemiImplicit(); break;
                    default: PassHeun(); break;
                }
                RunFrames++;
                break;
        }
        Frames++;
    }

    private Mode NextMode()
    {
        if (sequence == Sequence.None)
            return requested;
        if (phaseLeft == 0)
        {
            if (phase == Mode.IC)
            {
                phase = Mode.OP;
                phaseLeft = opFrames;
            }
            else if (sequence == Sequence.Repetitive)
            {
                phase = Mode.IC;
                phaseLeft = icFrames;
            }
            else
            {
                sequence = Sequence.None;
                requested = Mode.HOLD;
                return Mode.HOLD;
            }
        }
        phaseLeft--;
        return phase;
    }

    // ---- the passes -------------------------------------------------------------------------

    private void PassIC()
    {
        foreach (int g in generatorEntries)
            state[g] = 0;                     // every run starts at phase 0
        for (int i = 0; i < entries.Length; i++)
        {
            ref readonly var e = ref entries[i];
            if (e.Kind == OpKind.Integrator)
            {
                long ic = Sum(e.FirstTerm, e.SplitCount);
                state[i] = LimitState(ic << stateShift, e.OutSlot);
                Output(i, e.OutSlot);
            }
            else
            {
                Evaluate(i);
            }
        }
    }

    private void PassAlgebraic()
    {
        for (int i = 0; i < entries.Length; i++)
            if (entries[i].Kind != OpKind.Integrator)
                Evaluate(i);
    }

    private void PassSemiImplicit()
    {
        for (int i = 0; i < entries.Length; i++)
        {
            ref readonly var e = ref entries[i];
            if (e.Kind == OpKind.Integrator)
            {
                state[i] = LimitState(state[i] + Increment(i, in e), e.OutSlot);
                Output(i, e.OutSlot);
            }
            else
            {
                Evaluate(i);
            }
        }
    }

    private void PassEuler()
    {
        for (int i = 0; i < entries.Length; i++)
        {
            ref readonly var e = ref entries[i];
            if (e.Kind == OpKind.Integrator)
                increment[i] = Increment(i, in e);
            else
                Evaluate(i);
        }
        for (int i = 0; i < entries.Length; i++)
        {
            if (entries[i].Kind != OpKind.Integrator)
                continue;
            state[i] = LimitState(state[i] + increment[i], entries[i].OutSlot);
            Output(i, entries[i].OutSlot);
        }
    }

    private long[] heunStart = [];
    private long[] predicted = [];

    private void PassHeun()
    {
        // predictor: an Euler step from the frame's values
        Array.Copy(state, heunStart, state.Length);
        PassEuler();
        Array.Copy(increment, predicted, increment.Length);

        // corrector: the increment at the predicted point, then the mean of both
        for (int i = 0; i < entries.Length; i++)
        {
            ref readonly var e = ref entries[i];
            if (e.Kind == OpKind.Integrator)
                increment[i] = Increment(i, in e);
            else
                Evaluate(i);
        }
        for (int i = 0; i < entries.Length; i++)
        {
            if (entries[i].Kind != OpKind.Integrator)
                continue;
            long mean = (predicted[i] + increment[i] + 1) >> 1;
            state[i] = LimitState(heunStart[i] + mean, entries[i].OutSlot);
            Output(i, entries[i].OutSlot);
        }
    }

    /// <summary>OP: every generator's phase moves on by its step (48 bits, wrapping) before the frame's pass.</summary>
    private void AdvanceGenerators()
    {
        foreach (int i in generatorEntries)
            state[i] = (state[i] + generators[entries[i].FunctionIndex].PhaseStep) & PhaseMask;
    }

    /// <summary>The generator's wave at a 32-bit phase, in value format (±1 machine unit).</summary>
    private long Wave(Waveform w, long phase) => w switch
    {
        Waveform.Sine => Interpolate(phase),
        Waveform.Ramp => (phase >> (Formats.PhaseBits - 1 - vf)) - one,   // -1 .. +1 over one period
        _ => phase < HalfPeriod ? one : -one,                              // +1 in the first half period
    };

    private long Interpolate(long phase)
    {
        long index = phase >> (Formats.PhaseBits - 10);                    // 1024 intervals
        long frac = (phase >> (Formats.PhaseBits - 32)) & 0x3F_FFFF;       // the next 22 bits
        long y0 = sine[index], y1 = sine[index + 1];
        return y0 + (((y1 - y0) * frac + (1L << 21)) >> 22);
    }

    // ---- the arithmetic (what the RTL does) ---------------------------------------------------

    /// <summary>One input term: value x coefficient, rounded back to value format.</summary>
    private long TermValue(int t)
    {
        ref readonly var term = ref terms[t];
        return (values[term.Slot] * term.Coefficient + coefHalf) >> cf;
    }

    private long Sum(int first, int count)
    {
        long s = 0;
        for (int t = first; t < first + count; t++)
            s += TermValue(t);
        return s;
    }

    /// <summary>The integrator's state increment this frame: G x Σ inputs.</summary>
    private long Increment(int i, in TableEntry e)
    {
        long sum = Sum(e.FirstTerm + e.SplitCount, e.TermCount - e.SplitCount);
        return (long)(((Int128)sum * gain[i] + gainHalf) >> Formats.GainShift);
    }

    private long LimitState(long s, int slot)
    {
        if (s > stateOne || s < -stateOne)
        {
            overload[slot] = true;
            AnyOverload = true;
        }
        return Math.Clamp(s, -stateLimit, stateLimit);
    }

    private void Output(int i, int slot) => Set(slot, -((state[i] + stateHalf) >> stateShift));

    private long Clamp(long v) => Math.Clamp(v, -limit, limit);

    /// <summary>Writes an output: overload lamp above 1 machine unit, limited at 1.25, peak value.</summary>
    private void Set(int slot, long raw)
    {
        if (raw > one || raw < -one)
        {
            overload[slot] = true;
            AnyOverload = true;
        }
        long v = Math.Clamp(raw, -limit, limit);
        values[slot] = v;
        long a = Math.Abs(v);
        if (a > peak[slot])
            peak[slot] = a;
    }

    private void Evaluate(int i)
    {
        ref readonly var e = ref entries[i];
        switch (e.Kind)
        {
            case OpKind.Summer:
                Set(e.OutSlot, -Sum(e.FirstTerm, e.TermCount));
                break;
            case OpKind.Scale:
                Set(e.OutSlot, TermValue(e.FirstTerm));
                break;
            case OpKind.Multiplier:
            {
                long a = Clamp(TermValue(e.FirstTerm));
                long b = Clamp(TermValue(e.FirstTerm + 1));
                Set(e.OutSlot, (a * b + valueHalf) >> vf);
                break;
            }
            case OpKind.Function:
                Set(e.OutSlot, Lookup(functions[e.FunctionIndex], TermValue(e.FirstTerm)));
                break;
            case OpKind.Generator:
            {
                var g = generators[e.FunctionIndex];
                Set(e.OutSlot, (Wave(g.Waveform, state[i]) * g.AmplitudeCoefficient + coefHalf) >> cf);
                break;
            }
            case OpKind.Comparator:
            {
                long c = Sum(e.FirstTerm + 2, e.TermCount - 2);
                Set(e.OutSlot, TermValue(c >= 0 ? e.FirstTerm : e.FirstTerm + 1));
                break;
            }
        }
    }

    /// <summary>Table lookup with linear interpolation over x = -1 .. +1 (1024 intervals).</summary>
    private long Lookup(long[] points, long x)
    {
        x = Math.Clamp(x, -one, one);
        int shift = vf + 1 - 10;            // (x + 1) spans 2^(vf+1); 1024 intervals
        long u = x + one;
        long index = Math.Min(u >> shift, FunctionTable.Intervals - 1);
        long frac = u - (index << shift);
        long y0 = points[index], y1 = points[index + 1];
        return y0 + (((y1 - y0) * frac + (1L << (shift - 1))) >> shift);
    }

    // ---- switching tables --------------------------------------------------------------------

    private void Install(Table next, bool carryOver)
    {
        var oldTable = table;
        var oldValues = values;
        var oldState = state;
        var oldEntries = entries;

        table = next;
        f = next.Formats;               // a 1 or 2 µs frame, chosen per patch (D8)
        entries = next.Entries;
        terms = (Term[])next.Terms.Clone();
        values = new long[next.SlotNames.Length];
        overload = new bool[values.Length];
        AnyOverload = false;
        peak = new long[values.Length];
        state = new long[entries.Length];
        increment = new long[entries.Length];
        heunStart = new long[entries.Length];
        predicted = new long[entries.Length];
        gain = [.. entries.Select(e => e.Kind == OpKind.Integrator ? f.IntegratorGain(e.TimeScale) : 0L)];
        functions = [.. next.Functions.Select(t => t.Quantize(f))];
        generators = next.Generators;
        generatorEntries = [.. Enumerable.Range(0, next.Entries.Length).Where(i => next.Entries[i].Kind == OpKind.Generator)];

        if (carryOver)
        {
            // values and integrator states of elements that stay on the panel carry over
            for (int s = 0; s < values.Length; s++)
                if (oldTable.HasSlot(next.SlotNames[s]))
                    values[s] = oldValues[oldTable.SlotOf(next.SlotNames[s])];
            var oldIndex = oldEntries.Select((e, i) => (e.Name, i)).ToDictionary(x => x.Name, x => x.i, StringComparer.Ordinal);
            for (int i = 0; i < entries.Length; i++)
                if (entries[i].Kind is OpKind.Integrator or OpKind.Generator && oldIndex.TryGetValue(entries[i].Name, out int j)
                    && oldEntries[j].Kind == entries[i].Kind)
                    state[i] = oldState[j];     // integrator states and generator phases go on
        }
        foreach (var (slot, value) in next.Constants)
            values[slot] = value;
    }
}
