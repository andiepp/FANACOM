using System.Globalization;
using AnalogComputer.Engine;

namespace AnalogComputer.Panel;

/// <summary>
/// The scaling help (design 6.5). After a run, every element whose peak is near or over the limit
/// (or very small) gets a scale factor c for its output, and the cords where the factor goes:
/// its input cords (and IC) × c, the cords it feeds × 1/c, so the rest of the patch is unchanged.
/// </summary>
public static class Scaling
{
    /// <summary>Peaks above this are marked; the advice aims at <see cref="Target"/>.</summary>
    public const double High = 0.9;
    public const double Low = 0.1;
    public const double Target = 0.8;

    /// <summary>Values are limited here, so an overloaded element's true peak is unknown.</summary>
    public const double Rail = 1.25;

    public enum Level { Overload, High, Low }

    /// <summary>What to change at one cord.</summary>
    public sealed record Change(Wire Wire, string Text);

    public sealed record Advice(string Element, double Peak, Level Level, double Factor, IReadOnlyList<Change> Inputs, IReadOnlyList<Change> Outputs, string? Note)
    {
        public string Title => Level switch
        {
            Level.Overload => $"{Element} overloaded (peak ≥ {Num(Peak)}): scale its output by {Num(Factor)} or less",
            Level.High => $"{Element} near the limit (peak {Num(Peak)}): scale its output by {Num(Factor)}",
            _ => $"{Element} poorly used (peak {Num(Peak)}): scale its output by {Num(Factor)}",
        };
    }

    /// <summary>
    /// The advice for a run: <paramref name="peakOf"/> gives an element's peak (null: not measured),
    /// <paramref name="overloaded"/> whether its lamp lit.
    /// </summary>
    public static IReadOnlyList<Advice> Analyze(PanelDocument doc, Func<string, double?> peakOf, Func<string, bool> overloaded)
    {
        var list = new List<Advice>();
        foreach (var e in doc.Elements.Where(e => e.Kind is ElementKind.Integrator or ElementKind.Summer or ElementKind.Multiplier)
                     .OrderBy(e => e.Kind).ThenBy(e => e.Number))
        {
            if (peakOf(e.Name) is not { } peak || peak <= 0)
                continue;
            bool over = overloaded(e.Name) || peak > 1;
            var level = over ? Level.Overload : peak > High ? Level.High : peak < Low ? Level.Low : (Level?)null;
            if (level is not { } lv)
                continue;
            double c = Factor(lv == Level.Overload ? Math.Max(peak, Rail) : peak);
            list.Add(Make(doc, e, Math.Min(peak, Rail), lv, c));
        }
        return [.. list.OrderBy(a => a.Level)];
    }

    /// <summary>The factor that brings the peak to about <see cref="Target"/>, rounded down to two digits.</summary>
    public static double Factor(double peak)
    {
        double c = Target / peak;
        double digits = Math.Pow(10, 1 - Math.Floor(Math.Log10(c)));
        return Math.Max(0.01, Math.Min(10, Math.Floor(c * digits) / digits));
    }

    private static Advice Make(PanelDocument doc, PanelElement e, double peak, Level level, double c)
    {
        var inputs = new List<Change>();
        var ports = e.Kind switch
        {
            ElementKind.Integrator => new[] { "in1", "in2", "in3", "in4", "ic" },
            ElementKind.Summer => ["in1", "in2", "in3", "in4"],
            _ => ["x1", "x2"],
        };
        string? note = null;
        if (e.Kind == ElementKind.Multiplier)
        {
            // a product scales with either factor: one of the two inputs is enough
            note = $"{e.Name} is a product: change one of its two inputs by {Num(c)}, not both.";
            foreach (var port in ports)
                if (doc.WireAt(e.Name, port) is { } w)
                    inputs.Add(new Change(w, $"{Cord(w)}: the value at {port} × {Num(c)} (upstream, or scale {w.From}'s output)"));
        }
        else
        {
            foreach (var port in ports)
                if (doc.WireAt(e.Name, port) is { } w)
                    inputs.Add(new Change(w, Into(doc, w, c)));
        }

        var outputs = new List<Change>();
        foreach (var w in doc.Wires.Where(w => w.From == e.Name))
            outputs.Add(new Change(w, From(doc, w, 1 / c)));
        if (doc.Scope.Channels.Contains(e.Name))
            note = (note is null ? "" : note + " ") + $"The scope then shows {e.Name} × {Num(c)}.";
        return new Advice(e.Name, peak, level, c, inputs, outputs, note);
    }

    /// <summary>A cord into the element to rescale: its coefficient × k.</summary>
    private static string Into(PanelDocument doc, Wire w, double k)
    {
        var src = doc.Find(w.From);
        if (src is { Kind: ElementKind.Potentiometer } pot)
            return Cord(w) + ": " + Pot(doc, pot, k, w);
        return Cord(w) + ": " + Coefficient(doc, w, k);
    }

    /// <summary>A cord the element feeds: the coefficient there × k (through a potentiometer if there is one).</summary>
    private static string From(PanelDocument doc, Wire w, double k)
    {
        var target = doc.Find(w.To);
        switch (target?.Kind)
        {
            case ElementKind.Potentiometer:
                return Cord(w) + ": " + Pot(doc, target, k, null);
            case ElementKind.Multiplier:
                return Cord(w) + $": × {Num(k)}; {w.To} is a product, so its output changes by {Num(k)} too (or scale its other input by {Num(1 / k)})";
            case ElementKind.Function:
                return Cord(w) + $": × {Num(k)}; a function generator's argument has a fixed scale, so put the factor into the curve instead";
            case ElementKind.Comparator:
                return Cord(w) + $": × {Num(k)}; scale the comparator's other inputs the same way";
            default:
                return Cord(w) + ": " + Coefficient(doc, w, k);
        }
    }

    /// <summary>A potentiometer's setting × k; above 1 the weight 10 at its cords takes the rest.</summary>
    private static string Pot(PanelDocument doc, PanelElement pot, double k, Wire? only)
    {
        double a = pot.Setting * k;
        var outs = doc.Wires.Where(x => x.From == pot.Name).ToList();
        string shared = only is not null && outs.Count > 1
            ? $" ({pot.Name} also feeds {string.Join(", ", outs.Where(x => x != only).Select(x => x.To))}: give this cord a potentiometer of its own)"
            : "";
        if (a <= 1)
            return $"{pot.Name} {Num(pot.Setting, 3)} → {Num(a, 3)}{shared}";
        var weighted = outs.Where(x => x.Weight == 1 && Weighted(doc, x)).ToList();
        if (a <= 10 && weighted.Count == outs.Count && outs.Count > 0)
            return $"{pot.Name} {Num(pot.Setting, 3)} → {Num(a / 10, 3)} and weight 10 at {string.Join(", ", outs.Select(Jack))}{shared}";
        return $"{pot.Name} would need {Num(a, 3)}, more than 1: put a summer with weight 10 after it, or rescale further upstream{shared}";
    }

    /// <summary>A cord without a potentiometer: its weight × k.</summary>
    private static string Coefficient(PanelDocument doc, Wire w, double k)
    {
        double coef = w.Weight * k;
        bool weighted = Weighted(doc, w);
        if (Math.Abs(coef - 10) < 1e-9 && weighted)
            return "weight 10";
        if (Math.Abs(coef - 1) < 1e-9)
            return "weight 1";
        if (coef < 1)
            return $"put a potentiometer at {Num(coef, 3)} into it" + (w.Weight != 1 ? " and set weight 1" : "");
        if (coef <= 10 && weighted)
            return $"weight 10 and a potentiometer at {Num(coef / 10, 3)}";
        return $"needs a gain of {Num(coef)}: more than the jack's weight; rescale upstream as well";
    }

    private static bool Weighted(PanelDocument doc, Wire w) =>
        doc.Find(w.To) is { } t && t.Type.Ports[t.Type.PortIndex(w.Port)].Weighted;

    public static string Cord(Wire w) => $"{w.From} → {Jack(w)}";

    private static string Jack(Wire w) => $"{w.To}.{w.Port}";

    private static string Num(double v, int decimals = 2)
    {
        string f = "0." + new string('#', Math.Max(decimals, 2));
        return v.ToString(f, CultureInfo.InvariantCulture);
    }
}
