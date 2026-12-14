using AnalogComputer.Engine;

namespace AnalogComputer.Panel;

/// <summary>
/// Turns the drawing on the panel into an engine patch. A jack without a cord is 0 V, as on a real
/// machine; where the engine needs a source there, the patch gets a hidden zero.
/// </summary>
public static class PanelCompiler
{
    /// <summary>The hidden zero: a potentiometer at 0 from a hidden reference.</summary>
    public const string Zero = "~0";
    private const string One = "~1";

    /// <summary>The largest time scale of an integrator, k0 and the global factor together.</summary>
    public const int MaxTimeScale = 1000;

    /// <summary>The patch for the panel; probed potentiometers (on the scope) get a value slot of their own.</summary>
    public static Patch ToPatch(PanelDocument doc)
    {
        bool zeroUsed = false;
        // switches and buttons are inputs to the engine (slots the host or the board writes, design 6.11)
        var cap = doc.Capacity;
        var patch = new Patch { Capacity = cap with { Potentiometers = cap.Potentiometers + 1, Inputs = cap.Inputs + cap.Switches + cap.Buttons + cap.Accels } };
        var probed = new HashSet<string>(doc.Scope.Channels.Where(c => c is not null)!, StringComparer.Ordinal);
        // an LED shows the value slot of each source: a potentiometer there needs one of its own
        foreach (var w in doc.Wires)
            if (doc.Find(w.To) is { } light && BoardSupport.IsLight(light.Kind))
                probed.Add(w.From);

        string ZeroSource()
        {
            zeroUsed = true;
            return Zero;
        }

        Link? Cord(PanelElement e, string port) =>
            doc.WireAt(e.Name, port) is { } w ? new Link(w.From, w.Weight) : null;

        Link CordOrZero(PanelElement e, string port) => Cord(e, port) ?? new Link(ZeroSource());

        int global = doc.Run.TimeScale;
        if (global is not (1 or 10 or 100 or 1000))
            throw new PatchException($"global time scale {global}; the machine has 1, 10, 100 and 1000");

        foreach (var e in doc.Elements)
        {
            switch (e.Kind)
            {
                case ElementKind.Integrator:
                {
                    // the global time scale is folded into every integrator's k0 (design 4.5)
                    long k0 = (long)e.TimeScale * global;
                    if (k0 > MaxTimeScale)
                        throw new PatchException($"{e.Name}: k0 = {e.TimeScale} × time scale {global} = {k0}; the machine goes up to {MaxTimeScale}");
                    var el = patch.Integrator(e.Name, (int)k0);
                    foreach (var p in new[] { "in1", "in2", "in3", "in4" })
                        if (Cord(e, p) is { } l)
                            el.Inputs.Add(l);
                    if (Cord(e, "ic") is { } ic)
                        el.InitialCondition.Add(ic);
                    break;
                }
                case ElementKind.Summer:
                {
                    var el = patch.Summer(e.Name);
                    foreach (var p in new[] { "in1", "in2", "in3", "in4" })
                        if (Cord(e, p) is { } l)
                            el.Inputs.Add(l);
                    if (el.Inputs.Count == 0)
                        el.Inputs.Add(new Link(ZeroSource()));
                    break;
                }
                case ElementKind.Potentiometer:
                {
                    var el = patch.Potentiometer(e.Name, Math.Clamp(e.Setting, 0, 1), CordOrZero(e, "in").Source);
                    el.Probed = probed.Contains(e.Name);
                    break;
                }
                case ElementKind.Multiplier:
                    patch.Multiplier(e.Name, CordOrZero(e, "x1").Source, CordOrZero(e, "x2").Source);
                    break;
                case ElementKind.Function:
                    patch.Function(e.Name, Functions.Get(e.Function), CordOrZero(e, "x").Source);
                    break;
                case ElementKind.Comparator:
                {
                    var el = patch.Comparator(e.Name, "", "");
                    el.Inputs.Clear();
                    el.Inputs.Add(CordOrZero(e, "a"));
                    el.Inputs.Add(CordOrZero(e, "b"));
                    el.Control.Add(CordOrZero(e, "c"));
                    break;
                }
                case ElementKind.Reference:
                    patch.Reference(e.Name, e.Setting < 0 ? -1 : 1);
                    break;
                case ElementKind.Input or ElementKind.Switch or ElementKind.Button or ElementKind.Accel:
                    patch.Input(e.Name);
                    break;
                case ElementKind.Generator:
                    patch.Generator(e.Name, e.Waveform, e.Frequency, Math.Clamp(e.Setting, 0, 1));
                    break;
            }
        }

        if (zeroUsed)
        {
            patch.Reference(One, 1);
            patch.Potentiometer(Zero, 0, One);
        }
        return patch;
    }

    /// <summary>The element counts the panel uses, checked against the machine (the hidden zero is not counted).</summary>
    public static string? CheckCounts(PanelDocument doc)
    {
        foreach (var t in ElementType.All)
            if (doc.Free(t) < 0)
                return $"{-doc.Free(t)} {t.Title.ToLowerInvariant()}(s) too many; the machine has {t.Count(doc.Capacity)}";
        return null;
    }

    /// <summary>Builds the engine table, or says why the patch cannot run.</summary>
    public static (Table? Table, string? Error) Build(PanelDocument doc)
    {
        if (CheckCounts(doc) is { } countError)
            return (null, countError);
        try
        {
            return (Translator.BuildForMachine(ToPatch(doc), profile: doc.Profile), null);   // the board's shortest frame that fits
        }
        catch (PatchException ex)
        {
            return (null, ex.Message);
        }
    }
}
