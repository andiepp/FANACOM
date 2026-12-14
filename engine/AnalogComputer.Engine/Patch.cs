namespace AnalogComputer.Engine;

/// <summary>
/// The kinds of element. Switch, Button, Led and Lamp are the board's own (the board support package,
/// design 6.11): the panel compiles switches and buttons into inputs (host-written slots) and LEDs into
/// nothing but a slot for each of their sources, so the engine itself never sees them. Led is the Arty's
/// RGB LED (three colours), Lamp a one-colour LED (the MAX1000's LED0 … LED7).
/// </summary>
public enum ElementKind { Integrator, Summer, Potentiometer, Multiplier, Function, Comparator, Reference, Input, Generator, Switch, Button, Led, Lamp, Accel }

/// <summary>The waveforms of the signal generator.</summary>
public enum Waveform { Sine, Ramp, Square }

/// <summary>A wire into an element input: the element it comes from and the input weight (1 or 10).</summary>
public readonly record struct Link(string Source, int Weight = 1);

/// <summary>One element on the patch panel, with the classic conventions of design section 3.</summary>
public sealed class Element
{
    internal Element(string name, ElementKind kind)
    {
        Name = name;
        Kind = kind;
    }

    public string Name { get; }
    public ElementKind Kind { get; }

    /// <summary>Potentiometer setting (0..1), reference value (+1 or -1) or generator amplitude (0..1).</summary>
    public double Setting { get; set; }

    /// <summary>Integrator time scale k0: 1, 10, 100 or 1000.</summary>
    public int TimeScale { get; set; } = 1;

    /// <summary>
    /// Summer and integrator inputs (up to 4); the potentiometer's one input; the multiplier's x1 and x2;
    /// the function generator's x; the comparator's a and b.
    /// </summary>
    public List<Link> Inputs { get; } = [];

    /// <summary>Integrator initial condition: y = -IC in IC mode.</summary>
    public List<Link> InitialCondition { get; } = [];

    /// <summary>Comparator control: y = a if the weighted sum of these is &gt;= 0, else b.</summary>
    public List<Link> Control { get; } = [];

    public FunctionTable? Function { get; set; }

    /// <summary>Signal generator: waveform and frequency in Hz (real time).</summary>
    public Waveform Waveform { get; set; }
    public double Frequency { get; set; }

    /// <summary>A potentiometer whose output is probed or goes to an output needs a value slot of its own.</summary>
    public bool Probed { get; set; }

    public Element In(string source, int weight = 1)
    {
        Inputs.Add(new Link(source, weight));
        return this;
    }

    public Element Ic(string source, int weight = 1)
    {
        InitialCondition.Add(new Link(source, weight));
        return this;
    }

    public Element Ctl(string source, int weight = 1)
    {
        Control.Add(new Link(source, weight));
        return this;
    }

    public override string ToString() => $"{Name} ({Kind})";
}

/// <summary>How many elements of each kind the machine has (design 3.2, decision D2).</summary>
public sealed record Capacity(
    int Integrators = 16,
    int Summers = 32,
    int Potentiometers = 64,
    int Multipliers = 8,
    int Functions = 4,
    int Comparators = 4,
    int Inputs = 9,
    int Generators = 4,
    int InputsPerAmplifier = 4,
    int InitialConditionInputs = 2,
    int Switches = 2,
    int Buttons = 4,
    int Leds = 2,
    int Lamps = 0,
    int Accels = 0)
{
    public static Capacity Default { get; } = new();
}

/// <summary>A patch: the elements on the panel and the wires between them.</summary>
public sealed class Patch
{
    private readonly List<Element> elements = [];
    private readonly Dictionary<string, Element> byName = new(StringComparer.Ordinal);

    public Capacity Capacity { get; init; } = Capacity.Default;

    public IReadOnlyList<Element> Elements => elements;

    public Element this[string name] =>
        byName.TryGetValue(name, out var e) ? e : throw new PatchException($"no element {name}");

    public bool Contains(string name) => byName.ContainsKey(name);

    public Element Integrator(string name, int timeScale = 1)
    {
        var e = Add(name, ElementKind.Integrator);
        e.TimeScale = timeScale;
        return e;
    }

    public Element Summer(string name) => Add(name, ElementKind.Summer);

    public Element Potentiometer(string name, double setting, string source)
    {
        var e = Add(name, ElementKind.Potentiometer);
        e.Setting = setting;
        return e.In(source);
    }

    public Element Multiplier(string name, string x1, string x2) => Add(name, ElementKind.Multiplier).In(x1).In(x2);

    public Element Function(string name, FunctionTable table, string source)
    {
        var e = Add(name, ElementKind.Function);
        e.Function = table;
        return e.In(source);
    }

    public Element Comparator(string name, string a, string b) => Add(name, ElementKind.Comparator).In(a).In(b);

    public Element Reference(string name, double value)
    {
        var e = Add(name, ElementKind.Reference);
        e.Setting = value;
        return e;
    }

    public Element Input(string name) => Add(name, ElementKind.Input);

    /// <summary>A signal generator: y = amplitude · wave(2π·f·t), the phase starts at 0 in IC.</summary>
    public Element Generator(string name, Waveform waveform, double frequency, double amplitude = 1)
    {
        var e = Add(name, ElementKind.Generator);
        e.Waveform = waveform;
        e.Frequency = frequency;
        e.Setting = amplitude;
        return e;
    }

    public void Remove(string name)
    {
        var e = this[name];
        elements.Remove(e);
        byName.Remove(name);
    }

    private Element Add(string name, ElementKind kind)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new PatchException("an element needs a name");
        if (byName.ContainsKey(name))
            throw new PatchException($"{name} is already on the panel");
        var e = new Element(name, kind);
        elements.Add(e);
        byName.Add(name, e);
        return e;
    }
}
