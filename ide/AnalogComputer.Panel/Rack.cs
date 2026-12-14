using System.Text.Json.Serialization;
using AnalogComputer.Engine;

namespace AnalogComputer.Panel;

/// <summary>A module of the rack's library (design 6.9): which elements it holds, how many, how wide it is.</summary>
/// <param name="Id">Its name in patch files.</param>
/// <param name="Plate">The title on its plate.</param>
/// <param name="Width">In rack units (one unit holds one module column).</param>
public sealed record RackModuleType(string Id, string Title, string Plate, ElementKind Kind, int Count, int Width)
{
    /// <summary>Potentiometers sit two above each other in a unit; everything else fills the unit's height.</summary>
    public int Tiers => Kind == ElementKind.Potentiometer ? 2 : 1;

    public int Columns => (Count + Tiers - 1) / Tiers;

    public static IReadOnlyList<RackModuleType> Library { get; } =
    [
        new("integrator", "Integrator", "INT", ElementKind.Integrator, 1, 1),
        new("integrators4", "4 integrators", "INTEGRATORS", ElementKind.Integrator, 4, 4),
        new("summer", "Summer", "SUM", ElementKind.Summer, 1, 1),
        new("summers4", "4 summers", "SUMMERS", ElementKind.Summer, 4, 4),
        new("pots4", "4 potentiometers", "POTS", ElementKind.Potentiometer, 4, 2),
        new("pots8", "8 potentiometers", "POTENTIOMETERS", ElementKind.Potentiometer, 8, 4),
        new("multiplier", "Multiplier", "MUL", ElementKind.Multiplier, 1, 1),
        new("multipliers4", "4 multipliers", "MULTIPLIERS", ElementKind.Multiplier, 4, 4),
        new("function", "Function generator", "FN", ElementKind.Function, 1, 1),
        new("comparator", "Comparator", "CMP", ElementKind.Comparator, 1, 1),
        new("generator", "Signal generator", "GEN", ElementKind.Generator, 1, 1),
        new("references4", "4 references", "REFERENCES", ElementKind.Reference, 4, 4),
    ];

    public static RackModuleType Get(string id) =>
        Library.FirstOrDefault(t => t.Id == id) ?? throw new PatchException($"the rack has no module {id}");

    /// <summary>The smallest module that holds an element of this kind.</summary>
    public static RackModuleType Smallest(ElementKind kind) => Library.Where(t => t.Kind == kind).MinBy(t => t.Count)!;
}

/// <summary>A module placed in the rack: its library type, its row and unit, and the elements it holds.</summary>
public sealed class RackModule
{
    public string Type { get; set; } = "";
    public int Row { get; set; }
    public int At { get; set; }
    public List<string> Elements { get; set; } = [];

    [JsonIgnore]
    public RackModuleType Kind => RackModuleType.Get(Type);

    public RackModule Clone() => new() { Type = Type, Row = Row, At = At, Elements = [.. Elements] };
}

/// <summary>
/// The rack of a patch (design 6.9): rows of <see cref="Width"/> units the user fills with modules from the
/// library. It is only a view of the patch and part of its file; it never limits what the patch can use.
/// </summary>
public sealed class RackSetup
{
    public const int Width = 24;

    public List<RackModule> Modules { get; set; } = [];

    /// <summary>The rows in use (the view adds an empty one below them).</summary>
    public int Rows => Modules.Count == 0 ? 0 : Modules.Max(m => m.Row) + 1;

    public RackModule? ModuleOf(string element) => Modules.FirstOrDefault(m => m.Elements.Contains(element));

    /// <summary>Whether a module of this width fits at a row and unit, beside every module but the one ignored.</summary>
    public bool Fits(int width, int row, int at, RackModule? ignore = null) =>
        row >= 0 && at >= 0 && at + width <= Width
        && Modules.All(m => m == ignore || m.Row != row || at + width <= m.At || m.At + m.Kind.Width <= at);

    /// <summary>The first place, row by row from the left, where a module of this width fits.</summary>
    public (int Row, int At) FirstFree(int width)
    {
        for (int row = 0; ; row++)
            for (int at = 0; at + width <= Width; at++)
                if (Fits(width, row, at))
                    return (row, at);
    }

    public RackSetup Clone() => new() { Modules = [.. Modules.Select(m => m.Clone())] };
}

/// <summary>Placing, moving and removing rack modules, and the rack a patch gets when its file has none.</summary>
public static class RackPlan
{
    /// <summary>Element kinds that live in modules (the analog inputs are in the rack's fixed section).</summary>
    public static bool Modular(ElementKind kind) => kind is not (ElementKind.Input or ElementKind.Accel) && !BoardSupport.IsBoard(kind);

    /// <summary>The order of the classic fields (design 6.8), used for a rack made for a patch.</summary>
    private static readonly ElementKind[] FieldOrder =
    [
        ElementKind.Integrator, ElementKind.Multiplier, ElementKind.Function, ElementKind.Summer,
        ElementKind.Comparator, ElementKind.Reference, ElementKind.Generator, ElementKind.Potentiometer,
    ];

    /// <summary>The lowest names of a kind that are on no module and not on the patch either.</summary>
    public static List<string> FreeNames(PanelDocument doc, ElementKind kind, int count, IEnumerable<string>? taken = null)
    {
        var type = ElementType.Of(kind);
        var used = new HashSet<string>(doc.Rack?.Modules.SelectMany(m => m.Elements) ?? [], StringComparer.Ordinal);
        used.UnionWith(doc.Elements.Select(e => e.Name));
        if (taken is not null)
            used.UnionWith(taken);
        int max = type.Count(doc.Capacity);
        var names = new List<string>();
        for (int n = type.FirstNumber; names.Count < count && (max == int.MaxValue || n < type.FirstNumber + max); n++)
        {
            string name = type.NameOf(n - type.FirstNumber);
            if (!used.Contains(name))
                names.Add(name);
        }
        return names;
    }

    /// <summary>How many elements of a module's kind are left for new modules (references: always enough).</summary>
    public static int Left(PanelDocument doc, RackModuleType type)
    {
        int max = ElementType.Of(type.Kind).Count(doc.Capacity);
        if (max == int.MaxValue)
            return int.MaxValue;
        var onRack = doc.Rack?.Modules.SelectMany(m => m.Elements).Where(n => ElementType.Of(type.Kind).Prefix == Prefix(n)).Count() ?? 0;
        return max - onRack;
    }

    private static string Prefix(string name) => new([.. name.TakeWhile(char.IsLetter)]);

    /// <summary>Places a module from the library: it takes the lowest free element numbers of its kind.</summary>
    public static RackModule Place(PanelDocument doc, string typeId, int row, int at)
    {
        var rack = doc.Rack ??= new RackSetup();
        var type = RackModuleType.Get(typeId);
        if (!rack.Fits(type.Width, row, at))
            throw new PatchException("there is no room for the module there");
        var names = FreeNames(doc, type.Kind, type.Count);
        if (names.Count == 0)
            throw new PatchException($"every {ElementType.Of(type.Kind).Title.ToLowerInvariant()} of the machine is already on the rack");
        var m = new RackModule { Type = type.Id, Row = row, At = at, Elements = names };
        rack.Modules.Add(m);
        return m;
    }

    /// <summary>Moves a module to another row and unit, if it fits there.</summary>
    public static bool Move(PanelDocument doc, RackModule module, int row, int at)
    {
        if (doc.Rack is not { } rack || !rack.Fits(module.Kind.Width, row, at, module))
            return false;
        module.Row = row;
        module.At = at;
        Compress(rack);
        return true;
    }

    /// <summary>Removes a module and its elements from the patch (with their cords and scope channels).</summary>
    public static void Remove(PanelDocument doc, RackModule module)
    {
        foreach (var name in module.Elements)
            if (doc.Find(name) is not null)
                doc.Remove(name);
        doc.Rack?.Modules.Remove(module);
        if (doc.Rack is { } rack)
            Compress(rack);
    }

    /// <summary>Empty rows between modules close up.</summary>
    private static void Compress(RackSetup rack)
    {
        var rows = rack.Modules.Select(m => m.Row).Distinct().Order().ToList();
        foreach (var m in rack.Modules)
            m.Row = rows.IndexOf(m.Row);
    }

    /// <summary>
    /// Puts every element of the patch on a module: a patch without a rack gets one made for it, an element
    /// on no module gets the smallest module of its kind (filled with free elements) in the first free place.
    /// </summary>
    public static void Complete(PanelDocument doc)
    {
        if (doc.Rack is null)
        {
            doc.Rack = ForPatch(doc);
            return;
        }
        foreach (var e in doc.Elements.ToList())
            if (Modular(e.Kind) && doc.Rack.ModuleOf(e.Name) is null)
                AddFor(doc, [e.Name]);
    }

    /// <summary>A module of the smallest fitting type for these elements (of one kind), filled up with free ones.</summary>
    private static void AddFor(PanelDocument doc, List<string> names)
    {
        var rack = doc.Rack!;
        var kind = doc[names[0]].Kind;
        var type = RackModuleType.Library.Where(t => t.Kind == kind && t.Count >= names.Count).MinBy(t => t.Count)
            ?? RackModuleType.Library.Where(t => t.Kind == kind).MaxBy(t => t.Count)!;
        var elements = names.Take(type.Count).ToList();
        if (elements.Count < type.Count)
            elements.AddRange(FreeNames(doc, kind, type.Count - elements.Count, elements));
        var (row, at) = rack.FirstFree(type.Width);
        rack.Modules.Add(new RackModule { Type = type.Id, Row = row, At = at, Elements = elements });
    }

    /// <summary>A compact rack for a patch: its elements in blocks, in the order of the classic fields.</summary>
    public static RackSetup ForPatch(PanelDocument doc)
    {
        doc.Rack = new RackSetup();
        foreach (var kind in FieldOrder)
        {
            var names = doc.Elements.Where(e => e.Kind == kind).OrderBy(e => e.Number).Select(e => e.Name).ToList();
            int block = RackModuleType.Library.Where(t => t.Kind == kind).Max(t => t.Count);
            for (int i = 0; i < names.Count; i += block)
            {
                var chunk = names.Skip(i).Take(block).ToList();
                // a full block of singles' kind is one block module; a part of one stays single modules
                bool singles = RackModuleType.Smallest(kind).Count == 1 && chunk.Count < block;
                if (singles)
                    foreach (var n in chunk)
                        AddFor(doc, [n]);
                else
                    AddFor(doc, chunk);
            }
        }
        return doc.Rack;
    }

    /// <summary>The rack a new patch starts with: the modules of the last rack, holding the same elements, none in use.</summary>
    public static RackSetup Reuse(RackSetup? last) => last?.Clone() ?? Starter();

    /// <summary>The rack of the very first new patch: a little of everything.</summary>
    public static RackSetup Starter()
    {
        var doc = new PanelDocument { Rack = new RackSetup() };
        foreach (var id in new[] { "integrators4", "summers4", "pots8", "references4", "multipliers4", "function", "comparator", "generator" })
        {
            var (row, at) = doc.Rack.FirstFree(RackModuleType.Get(id).Width);
            Place(doc, id, row, at);
        }
        return doc.Rack;
    }
}
