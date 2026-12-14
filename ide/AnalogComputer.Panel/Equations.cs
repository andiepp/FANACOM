using System.Globalization;
using System.Text;
using AnalogComputer.Engine;

namespace AnalogComputer.Panel;

/// <summary>
/// The equations of a patch, derived from the drawing (design 6.5): potentiometers, summers and
/// multipliers are written out, so every integrator's equation is in terms of integrator outputs,
/// function generators, comparators, signal generators and inputs. Values in machine units, t in
/// seconds, with every inversion and time scale of the patch.
/// </summary>
public static class Equations
{
    /// <summary>A polynomial: monomial (factors joined by ·, "" for the constant) → coefficient.</summary>
    private sealed class Poly : Dictionary<string, double>
    {
        public Poly() : base(StringComparer.Ordinal) { }

        public static Poly Constant(double c)
        {
            var p = new Poly();
            if (c != 0)
                p[""] = c;
            return p;
        }

        public static Poly Atom(string name) => new() { [name] = 1 };

        public Poly Scaled(double k)
        {
            var p = new Poly();
            if (k != 0)
                foreach (var (m, c) in this)
                    p[m] = c * k;
            return p;
        }

        public void Add(Poly other)
        {
            foreach (var (m, c) in other)
            {
                double v = (TryGetValue(m, out double old) ? old : 0) + c;
                if (Math.Abs(v) < 1e-12)
                    Remove(m);
                else
                    this[m] = v;
            }
        }

        public Poly Times(Poly other)
        {
            var p = new Poly();
            foreach (var (m1, c1) in this)
                foreach (var (m2, c2) in other)
                    p.Add(new Poly { [Multiply(m1, m2)] = c1 * c2 });
            return p;
        }

        private static string Multiply(string a, string b) =>
            string.Join("·", a.Split('·', StringSplitOptions.RemoveEmptyEntries)
                .Concat(b.Split('·', StringSplitOptions.RemoveEmptyEntries))
                .Order(StringComparer.Ordinal));
    }

    /// <summary>One line of the equations: a section heading (Rhs null) or "Lhs = Rhs".</summary>
    public sealed record Line(string Lhs, string? Rhs);

    public static IReadOnlyList<Line> Derive(PanelDocument doc)
    {
        var cache = new Dictionary<string, Poly>(StringComparer.Ordinal);
        var busy = new HashSet<string>(StringComparer.Ordinal);
        var loops = new SortedSet<string>(StringComparer.Ordinal);

        Poly Source(PanelElement e, string port) =>
            doc.WireAt(e.Name, port) is { } w ? Expr(w.From).Scaled(w.Weight) : new Poly();

        Poly Sum(PanelElement e, IEnumerable<string> ports)
        {
            var p = new Poly();
            foreach (var port in ports)
                p.Add(Source(e, port));
            return p;
        }

        Poly Expr(string name)
        {
            if (cache.TryGetValue(name, out var done))
                return done;
            if (doc.Find(name) is not { } e)
                return new Poly();
            if (!busy.Add(name))
            {
                loops.Add(name);    // an algebraic loop: the element stays a name of its own
                return Poly.Atom(name);
            }
            var p = e.Kind switch
            {
                ElementKind.Summer => Sum(e, ["in1", "in2", "in3", "in4"]).Scaled(-1),
                ElementKind.Potentiometer => Source(e, "in").Scaled(e.Setting),
                ElementKind.Multiplier => Source(e, "x1").Times(Source(e, "x2")),
                ElementKind.Reference => Poly.Constant(e.Setting < 0 ? -1 : 1),
                _ => Poly.Atom(name),     // integrators, functions, comparators, generators, inputs
            };
            busy.Remove(name);
            cache[name] = p;
            return p;
        }

        var lines = new List<Line>();
        int global = doc.Run.TimeScale;
        var integrators = Sorted(doc, ElementKind.Integrator);
        if (integrators.Count > 0)
        {
            lines.Add(new Line("Integrators" + (global != 1 ? $" (global time scale ×{global})" : ""), null));
            foreach (var e in integrators)
            {
                int k0 = e.TimeScale * global;
                var rhs = Sum(e, ["in1", "in2", "in3", "in4"]).Scaled(-k0);
                lines.Add(new Line($"d{e.Name}/dt", Format(rhs)));
            }
            foreach (var e in integrators)
                lines.Add(new Line($"{e.Name}(0)", Format(Source(e, "ic").Scaled(-1))));
        }

        var functions = Sorted(doc, ElementKind.Function);
        var comparators = Sorted(doc, ElementKind.Comparator);
        var generators = Sorted(doc, ElementKind.Generator);
        if (functions.Count + comparators.Count + generators.Count > 0)
        {
            lines.Add(new Line("Functions, comparators, generators", null));
            foreach (var e in functions)
                lines.Add(new Line(e.Name, $"{FunctionOf(e.Function, Format(Source(e, "x")))}"));
            foreach (var e in comparators)
                lines.Add(new Line(e.Name, $"{Bracket(Format(Source(e, "a")))} if {Format(Source(e, "c"))} ≥ 0, else {Bracket(Format(Source(e, "b")))}"));
            foreach (var e in generators)
                lines.Add(new Line(e.Name, $"{Number(e.Setting)}·{Wave(e.Waveform)}({Number(e.Frequency)} Hz·t)"));
        }

        var algebraic = doc.Elements
            .Where(e => e.Kind is ElementKind.Summer or ElementKind.Multiplier
                || (e.Kind == ElementKind.Potentiometer && doc.Scope.Channels.Contains(e.Name)))
            .OrderBy(e => e.Kind).ThenBy(e => e.Number).ToList();
        if (algebraic.Count > 0)
        {
            lines.Add(new Line("Summers and multipliers", null));
            foreach (var e in algebraic)
                lines.Add(new Line(e.Name, Format(Expr(e.Name))));
        }

        // named parameters (design 6.10): the value in its units and how it sets the potentiometer
        var parameters = Sorted(doc, ElementKind.Potentiometer).Where(e => Parameter.HasRange(e)).ToList();
        if (parameters.Count > 0)
        {
            lines.Add(new Line("Parameters", null));
            foreach (var e in parameters)
                lines.Add(new Line(string.IsNullOrWhiteSpace(e.Label) ? e.Name : e.Label!,
                    $"{Parameter.WithUnit(e)}   {e.Name}: a = {Number(e.Setting)}, full scale {Parameter.Number(e.Maximum!.Value)}"));
        }

        // the MAX1000's accelerometer: each axis and its scale (D13: the chip's full scale is 1 MU)
        var axes = Sorted(doc, ElementKind.Accel);
        if (axes.Count > 0)
        {
            int g = doc.Run.AccelFullScale;
            lines.Add(new Line($"Accelerometer (±1 MU = ±{g} g)", null));
            foreach (var e in axes)
                lines.Add(new Line(e.Name, $"a_{char.ToLowerInvariant(e.Name[1])} / {g} g"));
        }

        // the board's LEDs (design 6.11): each colour and what it shows
        var leds = Sorted(doc, ElementKind.Led);
        var lit = leds.SelectMany(e => BoardSupport.Colours.Where(c => doc.WireAt(e.Name, c) is not null).Select(c => (e, c))).ToList();
        lit.AddRange(Sorted(doc, ElementKind.Lamp).Where(e => doc.WireAt(e.Name, "in") is not null).Select(e => (e, "in")));     // one colour: LED0 … LED7
        if (lit.Count > 0)
        {
            lines.Add(new Line("LEDs (0 … 1 MU: dark … full)", null));
            foreach (var (e, c) in lit)
                lines.Add(new Line(c == "in" ? e.Name : $"{e.Name} {c}", Format(Source(e, c))));
        }
        var probed = doc.Scope.Channels.Select((n, ch) => (n, ch)).Where(c => c.n is not null).ToList();
        if (probed.Count > 0)
        {
            lines.Add(new Line("Scope", null));
            foreach (var (n, ch) in probed)
                lines.Add(new Line($"{(char)('A' + ch)}", $"{n}"));
        }

        if (loops.Count > 0)
            lines.Insert(0, new Line($"Algebraic loop through {string.Join(", ", loops)}: written as names", null));
        return lines;
    }

    /// <summary>The equations as text, one per line, the equal signs aligned.</summary>
    public static string Text(PanelDocument doc)
    {
        var lines = Derive(doc);
        if (lines.Count == 0)
            return "No elements on the panel.";
        int width = lines.Where(l => l.Rhs is not null).Select(l => l.Lhs.Length).DefaultIfEmpty(0).Max();
        var sb = new StringBuilder();
        foreach (var l in lines)
        {
            if (l.Rhs is null)
            {
                if (sb.Length > 0)
                    sb.AppendLine();
                sb.AppendLine(l.Lhs);
            }
            else
            {
                sb.Append("  ").Append(l.Lhs.PadRight(width)).Append(" = ").AppendLine(l.Rhs);
            }
        }
        return sb.ToString();
    }

    private static List<PanelElement> Sorted(PanelDocument doc, ElementKind kind) =>
        [.. doc.Elements.Where(e => e.Kind == kind).OrderBy(e => e.Number)];

    /// <summary>A polynomial in reading order: linear terms first, the constant last.</summary>
    private static string Format(Poly p)
    {
        if (p.Count == 0)
            return "0";
        var terms = p.OrderBy(t => t.Key.Length == 0 ? int.MaxValue : t.Key.Count(c => c == '·'))
            .ThenBy(t => t.Key, StringComparer.Ordinal).ToList();
        var sb = new StringBuilder();
        foreach (var (m, c) in terms)
        {
            bool negative = c < 0;
            double a = Math.Abs(c);
            string body = m.Length == 0 ? Number(a) : Math.Abs(a - 1) < 1e-9 ? m : $"{Number(a)}·{m}";
            if (sb.Length == 0)
                sb.Append(negative ? "−" : "").Append(body);
            else
                sb.Append(negative ? " − " : " + ").Append(body);
        }
        return sb.ToString();
    }

    private static string Bracket(string s) => s.Contains(' ') ? $"({s})" : s;

    private static string Number(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

    private static string Wave(Waveform w) => w switch
    {
        Waveform.Sine => "sin",
        Waveform.Ramp => "ramp",
        _ => "square",
    };

    /// <summary>The function generator's curve with its argument put in for x.</summary>
    private static string FunctionOf(string? name, string x)
    {
        if (name is null || name.Contains(' ') || !name.Contains('x'))
            return name is null ? $"f({x})" : $"f({x}), f = {name}";
        string arg = Bracket(x);
        var sb = new StringBuilder();
        foreach (char ch in name)
        {
            if (ch != 'x')
            {
                sb.Append(ch);
                continue;
            }
            if (sb.Length > 0 && (char.IsLetterOrDigit(sb[^1]) || sb[^1] == 'π'))
                sb.Append('·');
            sb.Append(arg);
        }
        return sb.ToString();
    }
}
