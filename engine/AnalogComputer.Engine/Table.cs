namespace AnalogComputer.Engine;

/// <summary>What the engine does with one table entry.</summary>
public enum OpKind : byte
{
    /// <summary>y = -Σ terms.</summary>
    Summer,
    /// <summary>State += G · Σ input terms; y = -state. The first SplitCount terms are the IC.</summary>
    Integrator,
    /// <summary>y = term0 · term1.</summary>
    Multiplier,
    /// <summary>y = f(term0) from a table.</summary>
    Function,
    /// <summary>y = term0 if Σ control terms &gt;= 0, else term1. Terms: a, b, control...</summary>
    Comparator,
    /// <summary>y = term0: a probed potentiometer.</summary>
    Scale,
    /// <summary>y = amplitude · wave(phase); the phase (state) advances by a step every OP frame.</summary>
    Generator,
}

/// <summary>An input term: a value slot times a coefficient (potentiometer settings times the input weight).</summary>
/// <param name="Slot">The value slot read.</param>
/// <param name="Coefficient">The coefficient in the engine's format.</param>
/// <param name="Exact">The same coefficient in double, for the reference simulator.</param>
/// <param name="Potentiometers">The potentiometers folded into this coefficient.</param>
public readonly record struct Term(int Slot, long Coefficient, double Exact, string[] Potentiometers);

/// <summary>A signal generator's settings: in the engine's format and exact (for the reference simulator).</summary>
/// <param name="PhaseStep">Phase increment per frame (2^48 = one period).</param>
/// <param name="AmplitudeCoefficient">The amplitude in coefficient format.</param>
public readonly record struct GeneratorSpec(Waveform Waveform, double Frequency, double Amplitude, long PhaseStep, long AmplitudeCoefficient);

/// <summary>One element in evaluation order (FunctionIndex: the function table, or the generator).</summary>
public readonly record struct TableEntry(
    string Name,
    OpKind Kind,
    int OutSlot,
    int FirstTerm,
    int TermCount,
    int SplitCount,
    int TimeScale,
    int FunctionIndex);

/// <summary>
/// The element table the engine works through once per frame (design 4.2), built from a patch by
/// <see cref="Translator"/>. It is the only thing that changes when the user patches.
/// </summary>
public sealed class Table
{
    internal Table(
        Formats formats,
        TableEntry[] entries,
        Term[] terms,
        string[] slotNames,
        (int Slot, long Value)[] constants,
        FunctionTable[] functions,
        string[] inputs,
        GeneratorSpec[] generators)
    {
        Generators = generators;
        Formats = formats;
        Entries = entries;
        Terms = terms;
        SlotNames = slotNames;
        Constants = constants;
        Functions = functions;
        Inputs = inputs;
        for (int i = 0; i < slotNames.Length; i++)
            slotOf[slotNames[i]] = i;
    }

    private readonly Dictionary<string, int> slotOf = new(StringComparer.Ordinal);

    public Formats Formats { get; }
    public TableEntry[] Entries { get; }
    public Term[] Terms { get; }

    /// <summary>The element whose output each value slot holds.</summary>
    public string[] SlotNames { get; }

    /// <summary>Reference slots and their fixed values.</summary>
    public (int Slot, long Value)[] Constants { get; }

    public FunctionTable[] Functions { get; }

    /// <summary>The signal generators' settings, indexed by the entries' FunctionIndex.</summary>
    public GeneratorSpec[] Generators { get; }

    /// <summary>The analog inputs (XADC channels) by name.</summary>
    public string[] Inputs { get; }

    public int SlotOf(string name) =>
        slotOf.TryGetValue(name, out int s) ? s : throw new PatchException($"{name} has no value slot (a potentiometer that is not probed?)");

    public bool HasSlot(string name) => slotOf.ContainsKey(name);

    /// <summary>The order the entries are evaluated in, by name.</summary>
    public IEnumerable<string> Order => Entries.Select(e => e.Name);

    /// <summary>Clocks one frame needs with the given number of MAC lanes: one term per lane and clock.</summary>
    public int Clocks(int lanes = 2) => (Terms.Length + lanes - 1) / lanes;
}
