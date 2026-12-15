using System.Globalization;
using AnalogComputer.Engine;

namespace AnalogComputer.Panel;

/// <summary>One input jack of an element on the panel.</summary>
/// <param name="Name">The jack's name in files: in1..in4, ic, in, x1, x2, x, a, b, c.</param>
/// <param name="Weighted">The input weight can be 1 or 10; otherwise it is always 1.</param>
public sealed record Port(string Name, bool Weighted);

/// <summary>What every kind of element looks like to the panel: its prefix, its jacks, how many the machine has.</summary>
public sealed record ElementType(ElementKind Kind, string Prefix, string Title, int FirstNumber, Port[] Ports, string[]? Names = null)
{
    private static readonly Port[] Amplifier =
        [new("in1", true), new("in2", true), new("in3", true), new("in4", true)];

    public static ElementType Integrator { get; } = new(ElementKind.Integrator, "I", "Integrator", 1, [.. Amplifier, new("ic", true)]);
    public static ElementType Summer { get; } = new(ElementKind.Summer, "S", "Summer", 1, Amplifier);
    public static ElementType Potentiometer { get; } = new(ElementKind.Potentiometer, "P", "Potentiometer", 1, [new("in", false)]);
    public static ElementType Multiplier { get; } = new(ElementKind.Multiplier, "M", "Multiplier", 1, [new("x1", false), new("x2", false)]);
    public static ElementType Function { get; } = new(ElementKind.Function, "F", "Function generator", 1, [new("x", false)]);
    public static ElementType Comparator { get; } = new(ElementKind.Comparator, "C", "Comparator", 1, [new("a", true), new("b", true), new("c", true)]);
    public static ElementType Reference { get; } = new(ElementKind.Reference, "R", "Reference", 1, []);
    public static ElementType Input { get; } = new(ElementKind.Input, "A", "Analog input", 0, []);
    public static ElementType Generator { get; } = new(ElementKind.Generator, "G", "Signal generator", 1, []);

    // the board support package (design 6.11), named as printed on the board
    public static ElementType Switch { get; } = new(ElementKind.Switch, "SW", "Switch", 0, []);
    public static ElementType Button { get; } = new(ElementKind.Button, "BTN", "Button", 0, []);
    public static ElementType Led { get; } = new(ElementKind.Led, "LD", "LED", 4, [new("r", false), new("g", false), new("b", false)]);
    public static ElementType Lamp { get; } = new(ElementKind.Lamp, "LED", "LED", 0, [new("in", false)]);

    /// <summary>The MAX1000's accelerometer: one element per axis, named by its axis (AX, AY, AZ).</summary>
    public static ElementType Accel { get; } = new(ElementKind.Accel, "A", "Acceleration", 0, [], ["AX", "AY", "AZ"]);

    public static IReadOnlyList<ElementType> All { get; } =
        [Integrator, Summer, Potentiometer, Multiplier, Function, Comparator, Reference, Input, Generator, Switch, Button, Led, Lamp, Accel];

    /// <summary>The name of the kind's element i (from 0): its prefix and number, or its own name.</summary>
    public string NameOf(int i) => Names is { } n ? n[i] : Prefix + (FirstNumber + i);

    /// <summary>The element's number in its name (for a kind with names of its own: its index), or null if
    /// the name is not one of this kind.</summary>
    public int? NumberOf(string name)
    {
        if (Names is { } n)
            return Array.IndexOf(n, name) is int i and >= 0 ? i : null;
        return name.StartsWith(Prefix, StringComparison.Ordinal) && int.TryParse(name.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int k) ? k : null;
    }

    /// <summary>Whether the name is one this kind's elements can have on a machine of this capacity.</summary>
    public bool Fits(string name, Capacity c)
    {
        if (NumberOf(name) is not int n)
            return false;
        int first = Names is null ? FirstNumber : 0, max = Count(c);
        return n >= first && (max == int.MaxValue || n < first + max);
    }

    /// <summary>Every element has an output but the LEDs.</summary>
    public bool HasOutput => Kind is not (ElementKind.Led or ElementKind.Lamp);

    public static ElementType Of(ElementKind kind) => All.First(t => t.Kind == kind);

    /// <summary>How many the machine has (references: as many as the panel needs).</summary>
    public int Count(Capacity c) => Kind switch
    {
        ElementKind.Integrator => c.Integrators,
        ElementKind.Summer => c.Summers,
        ElementKind.Potentiometer => c.Potentiometers,
        ElementKind.Multiplier => c.Multipliers,
        ElementKind.Function => c.Functions,
        ElementKind.Comparator => c.Comparators,
        ElementKind.Input => c.Inputs,
        ElementKind.Generator => c.Generators,
        ElementKind.Switch => c.Switches,
        ElementKind.Button => c.Buttons,
        ElementKind.Led => c.Leds,
        ElementKind.Lamp => c.Lamps,
        ElementKind.Accel => c.Accels,
        _ => int.MaxValue,
    };

    public int PortIndex(string name)
    {
        int i = Array.FindIndex(Ports, p => p.Name == name);
        return i >= 0 ? i : throw new PatchException($"a {Title.ToLowerInvariant()} has no input {name}");
    }
}

/// <summary>An element on the panel: what the engine needs plus where it sits and what the user called it.</summary>
public sealed class PanelElement
{
    public required string Name { get; set; }
    public required ElementKind Kind { get; init; }

    /// <summary>Position of the symbol's top left corner, in panel units (pixels at 100 %).</summary>
    public double X { get; set; }
    public double Y { get; set; }

    /// <summary>Potentiometer setting 0..1, reference value +1 or -1, analog input value in SIM, generator amplitude 0..1.</summary>
    public double Setting { get; set; }

    /// <summary>Integrator time scale k0.</summary>
    public int TimeScale { get; set; } = 1;

    /// <summary>Function generator: the name of a function in <see cref="Functions"/>.</summary>
    public string? Function { get; set; }

    /// <summary>Signal generator: waveform and frequency in Hz.</summary>
    public Waveform Waveform { get; set; }
    public double Frequency { get; set; } = 1;

    /// <summary>Rotation of the symbol, clockwise in degrees: 0, 90, 180 or 270. The position is the rotated symbol's top left corner.</summary>
    public int Rotation { get; set; }

    /// <summary>A name the user gives a potentiometer (k spring, d damping), shown beside it.</summary>
    public string? Label { get; set; }

    /// <summary>A switch's or button's value when off or released: 0 (a step) or −1 (a control).</summary>
    public double OffValue { get; set; }

    /// <summary>A potentiometer as a parameter (design 6.10): its unit, and its range at full scale (a = value / maximum).</summary>
    public string? Unit { get; set; }
    public double? Minimum { get; set; }
    public double? Maximum { get; set; }

    public ElementType Type => ElementType.Of(Kind);

    public int Number => Type.NumberOf(Name) ?? throw new PatchException($"{Name} is not a name of kind {Kind}");

    public PanelElement Clone() => (PanelElement)MemberwiseClone();
}

/// <summary>A corner of a cord drawn by the user, in panel units.</summary>
public readonly record struct Bend(double X, double Y);

/// <summary>A patch cord from an element's output to one input jack of another element.</summary>
public sealed record Wire(string From, string To, string Port, int Weight = 1)
{
    /// <summary>The corners between the two jacks when the user has moved segments (null: routed automatically).</summary>
    public List<Bend>? Route { get; set; }
}

public enum ScopeDisplay { Time, XY }

public sealed class ScopeSettings
{
    /// <summary>Element outputs on channels A..D (null: channel off).</summary>
    public string?[] Channels { get; set; } = new string?[4];

    public ScopeDisplay Display { get; set; } = ScopeDisplay.Time;

    /// <summary>XY display: channel shown horizontally and vertically (0 = A).</summary>
    public int XChannel { get; set; }
    public int YChannel { get; set; } = 1;

    /// <summary>
    /// The time base: the sweep length in seconds, the same in every mode (0: the OP time). Every run
    /// starts a sweep; in manual OP the following ones start on channel A rising through zero.
    /// </summary>
    public double Window { get; set; }
}

public enum RunMode { Manual, Repetitive, Single }

public sealed class RunSettings
{
    public double IcSeconds { get; set; } = 0.01;
    public double OpSeconds { get; set; } = 1;
    public RunMode Mode { get; set; } = RunMode.Repetitive;
    public bool HaltOnOverload { get; set; }

    /// <summary>
    /// The global time scale (design 4.5): a factor 1, 10, 100 or 1000 on every integrator's k0, as the
    /// time-scale switch of the classic machines. The product must stay within the machine's 1000.
    /// </summary>
    public int TimeScale { get; set; } = 1;

    /// <summary>The MAX1000 accelerometer's full scale in g (2, 4, 8, 16): ±full scale = ±1 MU (D13).</summary>
    public int AccelFullScale { get; set; } = 2;
}

/// <summary>Everything on the patch panel: elements, wires, scope and run settings. Saved as a JSON file.</summary>
public sealed class PanelDocument
{
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public List<PanelElement> Elements { get; set; } = [];
    public List<Wire> Wires { get; set; } = [];
    public ScopeSettings Scope { get; set; } = new();
    public RunSettings Run { get; set; } = new();

    /// <summary>The rack of the patch (design 6.9); null until the IDE makes one (an older file has none).</summary>
    public RackSetup? Rack { get; set; }

    /// <summary>The machine the patch is built for (design 4.12): SIM's choice or the board's. Not saved with
    /// the patch: the same patch runs on any machine it fits.</summary>
    public BoardProfile Profile { get; set; } = BoardProfile.ArtyZ7;

    public Capacity Capacity => Profile.Capacity;

    public PanelElement? Find(string name) => Elements.FirstOrDefault(e => e.Name == name);

    public PanelElement this[string name] => Find(name) ?? throw new PatchException($"no element {name}");

    /// <summary>How many of a kind are free (references: always).</summary>
    public int Free(ElementType type) =>
        type.Count(Capacity) == int.MaxValue ? int.MaxValue : type.Count(Capacity) - Elements.Count(e => e.Kind == type.Kind);

    /// <summary>The lowest free number of a kind, as on a real patch field (I1 .. I16).</summary>
    public string NextName(ElementType type)
    {
        int max = type.Count(Capacity);
        for (int i = 0; max == int.MaxValue || i < max; i++)
        {
            string name = type.NameOf(i);
            if (Find(name) is null)
                return name;
        }
        throw new PatchException($"all {max} of kind {type.Title.ToLowerInvariant()} are in use");
    }

    /// <summary>Adds an element: the lowest free one of its kind, or the one named (a module plugged on the rack).</summary>
    public PanelElement Add(ElementType type, double x, double y, string? name = null)
    {
        if (name is not null)
        {
            if (Find(name) is not null)
                throw new PatchException($"{name} is already on the panel");
            if (!type.Fits(name, Capacity))
                throw new PatchException($"the machine has no {name}");
        }
        var e = new PanelElement
        {
            Name = name ?? NextName(type),
            Kind = type.Kind,
            X = x,
            Y = y,
            Setting = type.Kind switch
            {
                ElementKind.Potentiometer => 0.5,
                ElementKind.Reference => 1,
                ElementKind.Generator => 0.8,
                _ => 0,
            },
            Frequency = 1,
            TimeScale = 1,
            Function = type.Kind == ElementKind.Function ? Functions.All[0].Name : null,
        };
        Elements.Add(e);
        // the rack never limits the patch: an element on no module gets one
        if (Rack is not null && RackPlan.Modular(e.Kind) && Rack.ModuleOf(e.Name) is null)
            RackPlan.Complete(this);
        return e;
    }

    /// <summary>Removes an element and every wire at it; it leaves the scope.</summary>
    public void Remove(string name)
    {
        Elements.RemoveAll(e => e.Name == name);
        Wires.RemoveAll(w => w.From == name || w.To == name);
        for (int i = 0; i < Scope.Channels.Length; i++)
            if (Scope.Channels[i] == name)
                Scope.Channels[i] = null;
    }

    /// <summary>
    /// Gives an element another free number of its kind (an analog input A0 becomes A5, LED0 becomes LED3):
    /// its settings, cords, their paths and its scope channel go with it. On the rack it moves to the
    /// new number's place, as on a real machine, where the number is the place (a module for it is added
    /// if the rack has none).
    /// </summary>
    public void Rename(string name, string newName)
    {
        var e = this[name];
        if (newName == name)
            return;
        if (Find(newName) is not null)
            throw new PatchException($"{newName} is already on the panel");
        if (!e.Type.Fits(newName, Capacity))
            throw new PatchException($"the machine has no {newName}");
        e.Name = newName;
        for (int i = 0; i < Wires.Count; i++)
        {
            var w = Wires[i];
            if (w.From == name || w.To == name)
                Wires[i] = w with { From = w.From == name ? newName : w.From, To = w.To == name ? newName : w.To };
        }
        for (int i = 0; i < Scope.Channels.Length; i++)
            if (Scope.Channels[i] == name)
                Scope.Channels[i] = newName;
        if (Rack is not null && RackPlan.Modular(e.Kind) && Rack.ModuleOf(newName) is null)
            RackPlan.Complete(this);
    }

    /// <summary>Every name of an element's kind on this machine (none for the references, which have no
    /// limit): the ones another element has are taken; its own and the free ones it can take.</summary>
    public IEnumerable<(string Name, bool Taken)> NamesFor(PanelElement element)
    {
        var type = element.Type;
        int max = type.Count(Capacity);
        if (max == int.MaxValue)
            yield break;
        for (int i = 0; i < max; i++)
        {
            string name = type.NameOf(i);
            yield return (name, name != element.Name && Find(name) is not null);
        }
    }

    /// <summary>Plugs a cord into a jack; a jack takes one cord, so an old one there is pulled.</summary>
    public Wire Connect(string from, string to, string port, int weight = 1)
    {
        var target = this[to];
        if (!this[from].Type.HasOutput)
            throw new PatchException($"{from} is an LED: it has no output");
        var p = target.Type.Ports[target.Type.PortIndex(port)];
        if (!p.Weighted)
            weight = 1;
        var old = WireAt(to, port);
        Wires.RemoveAll(w => w.To == to && w.Port == port);
        // the same cord with another weight keeps the path the user gave it
        var wire = new Wire(from, to, port, weight) { Route = old is not null && old.From == from ? old.Route : null };
        Wires.Add(wire);
        return wire;
    }

    public Wire? WireAt(string to, string port) => Wires.FirstOrDefault(w => w.To == to && w.Port == port);

    public PanelDocument Clone() => PanelFile.Parse(PanelFile.Serialize(this));
}
