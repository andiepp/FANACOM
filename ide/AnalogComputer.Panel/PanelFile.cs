using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AnalogComputer.Engine;

namespace AnalogComputer.Panel;

/// <summary>Patch files: readable JSON (design 6.7).</summary>
public static class PanelFile
{
    public const string Extension = ".acpatch";
    public const string Format = "fpga-analog-computer-patch";   // kept from the working title: older files stay readable
    public const int Version = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed class FileContent
    {
        public string Format { get; set; } = PanelFile.Format;
        public int Version { get; set; } = PanelFile.Version;
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public List<ElementDto> Elements { get; set; } = [];
        public List<Wire> Wires { get; set; } = [];
        public ScopeSettings Scope { get; set; } = new();
        public RunSettings Run { get; set; } = new();
        public List<RackModule>? Rack { get; set; }
    }

    private sealed class ElementDto
    {
        public string Name { get; set; } = "";
        public ElementKind Kind { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double? Setting { get; set; }
        public int? TimeScale { get; set; }
        public string? Function { get; set; }
        public Waveform? Waveform { get; set; }
        public double? Frequency { get; set; }
        public int? Rotation { get; set; }
        public string? Label { get; set; }
        public string? Unit { get; set; }
        public double? Minimum { get; set; }
        public double? Maximum { get; set; }
        public double? OffValue { get; set; }
    }

    public static string Serialize(PanelDocument doc)
    {
        var content = new FileContent
        {
            Title = doc.Title,
            Description = doc.Description,
            Elements = [.. doc.Elements.Select(e => new ElementDto
            {
                Name = e.Name,
                Kind = e.Kind,
                X = e.X,
                Y = e.Y,
                Setting = e.Kind is ElementKind.Potentiometer or ElementKind.Reference or ElementKind.Input or ElementKind.Generator or ElementKind.Switch or ElementKind.Accel ? e.Setting : null,
                TimeScale = e.Kind == ElementKind.Integrator ? e.TimeScale : null,
                Function = e.Function,
                Waveform = e.Kind == ElementKind.Generator ? e.Waveform : null,
                Frequency = e.Kind == ElementKind.Generator ? e.Frequency : null,
                Rotation = e.Rotation != 0 ? e.Rotation : null,
                Label = string.IsNullOrWhiteSpace(e.Label) ? null : e.Label,
                Unit = Parameter.HasRange(e) ? e.Unit : null,
                Minimum = Parameter.HasRange(e) ? e.Minimum : null,
                Maximum = Parameter.HasRange(e) ? e.Maximum : null,
                OffValue = BoardSupport.IsKey(e.Kind) && e.OffValue < 0 ? -1 : null,
            })],
            Wires = doc.Wires,
            Scope = doc.Scope,
            Run = doc.Run,
            Rack = doc.Rack?.Modules,
        };
        return JsonSerializer.Serialize(content, Options);
    }

    public static PanelDocument Parse(string json)
    {
        var c = JsonSerializer.Deserialize<FileContent>(json, Options) ?? throw new PatchException("empty file");
        if (c.Format != Format)
            throw new PatchException("not a FANACOM patch file");
        if (c.Version > Version)
            throw new PatchException($"patch file version {c.Version}; this IDE reads up to {Version}");
        var doc = new PanelDocument
        {
            Title = c.Title,
            Description = c.Description,
            Scope = c.Scope,
            Run = c.Run,
        };
        if (Array.IndexOf(SerialImage.AccelFullScales, doc.Run.AccelFullScale) < 0)
            throw new PatchException($"the accelerometer has no full scale of {doc.Run.AccelFullScale} g (2, 4, 8 or 16)");
        if (doc.Scope.Channels.Length != 4)
            doc.Scope.Channels = [.. doc.Scope.Channels.Concat(new string?[4]).Take(4)];
        foreach (var e in c.Elements)
        {
            var type = ElementType.Of(e.Kind);
            if (type.NumberOf(e.Name) is null)
                throw new PatchException($"element name {e.Name} does not fit its kind {e.Kind}");
            if (doc.Find(e.Name) is not null)
                throw new PatchException($"{e.Name} is twice in the file");
            doc.Elements.Add(new PanelElement
            {
                Name = e.Name,
                Kind = e.Kind,
                X = e.X,
                Y = e.Y,
                Setting = e.Setting ?? (e.Kind == ElementKind.Reference ? 1 : 0),
                TimeScale = e.TimeScale ?? 1,
                Function = e.Kind == ElementKind.Function ? e.Function ?? Functions.All[0].Name : null,
                Waveform = e.Waveform ?? Waveform.Sine,
                Frequency = e.Frequency ?? 1,
                Rotation = ((e.Rotation ?? 0) % 360 + 360) % 360 / 90 * 90,
                Label = e.Label,
                OffValue = BoardSupport.IsKey(e.Kind) && e.OffValue < 0 ? -1 : 0,
            });
            if (e.Kind == ElementKind.Switch)
                doc.Elements[^1].Setting = doc.Elements[^1].Setting > 0 ? 1 : 0;
            if (e.Maximum is not null || e.Minimum is not null)
            {
                if (e.Kind != ElementKind.Potentiometer)
                    throw new PatchException($"{e.Name}: only a potentiometer has a range");
                if (Parameter.Check(e.Minimum, e.Maximum) is { } problem)
                    throw new PatchException($"{e.Name}: {problem}");
                var pot = doc.Elements[^1];
                Parameter.Set(pot, e.Label, e.Unit, e.Minimum, e.Maximum);
            }
        }
        foreach (var w in c.Wires)
        {
            if (doc.Find(w.From) is null || doc.Find(w.To) is null)
                throw new PatchException($"a cord from {w.From} to {w.To}: no such element");
            doc.Connect(w.From, w.To, w.Port, w.Weight).Route = w.Route is { Count: > 0 } r ? [.. r] : null;
        }
        if (c.Rack is { } modules)
        {
            var rack = new RackSetup();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in modules)
            {
                var type = RackModuleType.Get(m.Type);
                var prefix = ElementType.Of(type.Kind).Prefix;
                if (m.Elements.Count > type.Count || m.Elements.Any(n => !n.StartsWith(prefix, StringComparison.Ordinal) || !int.TryParse(n.AsSpan(prefix.Length), out _)))
                    throw new PatchException($"rack module {m.Type}: its elements do not fit it");
                if (m.Elements.Any(n => !seen.Add(n)))
                    throw new PatchException($"rack: an element is on two modules");
                if (!rack.Fits(type.Width, m.Row, m.At))
                    throw new PatchException($"rack module {m.Type} at row {m.Row}, unit {m.At}: no room");
                rack.Modules.Add(m);
            }
            doc.Rack = rack;
        }
        return doc;
    }

    public static PanelDocument Load(string path) => Parse(File.ReadAllText(path));

    public static void Save(PanelDocument doc, string path) => File.WriteAllText(path, Serialize(doc));
}
