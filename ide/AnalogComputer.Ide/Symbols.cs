using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AnalogComputer.Engine;
using AnalogComputer.Panel;

namespace AnalogComputer.Ide;

/// <summary>The side of a symbol a jack faces: where its cord comes in (or, for the output, goes out).</summary>
public enum Entry { Left, Top, Right, Bottom }

/// <summary>The size of a classic symbol and where its jacks are, in panel units (pixels at 100 %).</summary>
public sealed record SymbolShape(Size Size, Point Output, (Point At, Entry Entry)[] Inputs)
{
    private static readonly (Point, Entry)[] Amplifier =
        [(new(0, 14), Entry.Left), (new(0, 28), Entry.Left), (new(0, 42), Entry.Left), (new(0, 56), Entry.Left)];

    public static SymbolShape Of(ElementKind kind) => kind switch
    {
        ElementKind.Integrator => new(new(80, 70), new(80, 35), [.. Amplifier, (new(40, 0), Entry.Top)]),
        ElementKind.Summer => new(new(70, 70), new(70, 35), Amplifier),
        ElementKind.Potentiometer => new(new(60, 40), new(60, 20), [(new(0, 20), Entry.Left)]),
        ElementKind.Multiplier => new(new(70, 56), new(70, 28), [(new(0, 16), Entry.Left), (new(0, 40), Entry.Left)]),
        ElementKind.Function => new(new(70, 56), new(70, 28), [(new(0, 28), Entry.Left)]),
        ElementKind.Comparator => new(new(80, 70), new(80, 35), [(new(0, 18), Entry.Left), (new(0, 52), Entry.Left), (new(40, 70), Entry.Bottom)]),
        ElementKind.Reference => new(new(50, 30), new(50, 15), []),
        ElementKind.Input => new(new(56, 30), new(56, 15), []),
        ElementKind.Accel => new(new(56, 30), new(56, 15), []),
        ElementKind.Generator => new(new(70, 56), new(70, 28), []),
        // the board support package (design 6.11); an LED has no output (its point is never used)
        ElementKind.Switch or ElementKind.Button => new(new(60, 30), new(60, 18), []),
        ElementKind.Led => new(new(56, 56), new(56, 28), [(new(0, 14), Entry.Left), (new(0, 28), Entry.Left), (new(0, 42), Entry.Left)]),
        ElementKind.Lamp => new(new(44, 30), new(44, 15), [(new(0, 15), Entry.Left)]),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>The symbol's size as it stands on the panel (turned by 90° or 270°: width and height swap).</summary>
    public static Size SizeOf(PanelElement e)
    {
        var s = Of(e.Kind).Size;
        return e.Rotation is 90 or 270 ? new Size(s.Height, s.Width) : s;
    }

    public static Rect Bounds(PanelElement e) => new(new Point(e.X, e.Y), SizeOf(e));

    /// <summary>From the symbol's own coordinates (as drawn unturned) to the panel: turned about its centre, then placed.</summary>
    public static Matrix Transform(PanelElement e)
    {
        var s = Of(e.Kind).Size;
        var r = SizeOf(e);
        var m = Matrix.Identity;
        m.Translate(-s.Width / 2, -s.Height / 2);
        m.Rotate(e.Rotation);
        m.Translate(e.X + r.Width / 2, e.Y + r.Height / 2);
        return m;
    }

    public static Point Map(PanelElement e, Point local)
    {
        var p = Transform(e).Transform(local);
        return new Point(Math.Round(p.X, 6), Math.Round(p.Y, 6));
    }

    /// <summary>A side turned clockwise by the given degrees.</summary>
    public static Entry Turn(Entry side, int degrees) => (Entry)(((int)side + degrees / 90 % 4 + 4) % 4);

    /// <summary>One step away from a jack on the given side, out of the symbol.</summary>
    public static Vector Outward(Entry side) => side switch
    {
        Entry.Left => new Vector(-1, 0),
        Entry.Top => new Vector(0, -1),
        Entry.Right => new Vector(1, 0),
        _ => new Vector(0, 1),
    };

    public static Point OutputOf(PanelElement e) => Map(e, Of(e.Kind).Output);

    /// <summary>The side the output cord leaves from.</summary>
    public static Entry OutputSide(PanelElement e) => Turn(Entry.Right, e.Rotation);

    public static (Point At, Entry Entry) InputOf(PanelElement e, string port)
    {
        var s = Of(e.Kind);
        var (at, entry) = s.Inputs[e.Type.PortIndex(port)];
        return (Map(e, at), Turn(entry, e.Rotation));
    }
}

/// <summary>The colours of the patch panel; light like the symbol sheet, or dark.</summary>
public sealed class PanelPalette
{
    public required Brush Background { get; init; }
    public required Brush Grid { get; init; }
    public required Brush Fill { get; init; }
    public required Brush Ink { get; init; }
    public required Brush Faint { get; init; }
    public required Brush Wire { get; init; }
    public required Brush Selection { get; init; }
    public required Brush Lamp { get; init; }
    public required Brush Warning { get; init; }
    public required Brush Error { get; init; }
    public required Brush Tip { get; init; }
    public required Brush TipInk { get; init; }

    public static Brush[] Channels { get; } =
    [
        Frozen("#E0A100"), Frozen("#1C9BD6"), Frozen("#D2448F"), Frozen("#2E9E5B"),
    ];

    public static string ChannelName(int ch) => ((char)('A' + ch)).ToString();

    /// <summary>Lift symbols and cords off the paper with a soft shadow (design 6.8).</summary>
    public bool Shadows { get; init; }

    /// <summary>The instrument look: blueprint paper, symbols with a light gradient, a dark voltmeter tip in amber.</summary>
    public static PanelPalette Light { get; } = new()
    {
        Background = Retro.Vertical(Retro.C("#FBFDFF"), Retro.C("#EEF3F8")),
        Grid = Frozen("#DCE6EF"),
        Fill = Retro.Vertical(Retro.C("#FFFFFF"), Retro.C("#D6E1EC")),
        Ink = Frozen("#23476B"),
        Faint = Frozen("#5A6676"),
        Wire = Frozen("#5D6F84"),
        Selection = Frozen("#F28C28"),
        Lamp = Frozen("#E24B4A"),
        Warning = Frozen("#E08A00"),
        Error = Frozen("#C62828"),
        Tip = Retro.Vertical(Retro.C("#231E19"), Retro.C("#14110E")),
        TipInk = Frozen("#FFB066"),
        Shadows = true,
    };

    public static PanelPalette Dark { get; } = new()
    {
        Background = Frozen("#1B1F24"),
        Grid = Frozen("#2A3038"),
        Fill = Frozen("#232930"),
        Ink = Frozen("#C9D7E6"),
        Faint = Frozen("#8899AA"),
        Wire = Frozen("#8193A8"),
        Selection = Frozen("#F2A03C"),
        Lamp = Frozen("#FF5A57"),
        Warning = Frozen("#F2B33C"),
        Error = Frozen("#FF6B6B"),
        Tip = Frozen("#141210"),
        TipInk = Frozen("#FFB066"),
    };

    public static SolidColorBrush Frozen(string color)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        b.Freeze();
        return b;
    }
}

/// <summary>Draws the classic symbols of design section 3 (as in symbols.svg).</summary>
public sealed class SymbolPainter(PanelPalette palette, double pixelsPerDip)
{
    private readonly Pen ink = Make(palette.Ink, 1.6);
    private readonly Pen thin = Make(palette.Ink, 1.2);
    private readonly Typeface face = new("Segoe UI");
    private readonly Typeface bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private readonly Typeface mono = new("Consolas");

    public static Pen Make(Brush b, double w)
    {
        var p = new Pen(b, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        p.Freeze();
        return p;
    }

    public FormattedText Text(string s, double size, Brush brush, bool isBold = false, bool isMono = false) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, isMono ? mono : isBold ? bold : face, size, brush, pixelsPerDip);

    public void DrawText(DrawingContext dc, string s, double size, Brush brush, Point at, double alignX = 0, bool isBold = false, bool isMono = false)
    {
        var t = Text(s, size, brush, isBold, isMono);
        dc.DrawText(t, new Point(at.X - alignX * t.Width, at.Y));
    }

    private static StreamGeometry Poly(params Point[] pts)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(pts[0], true, true);
            c.PolyLineTo(pts[1..], true, true);
        }
        g.Freeze();
        return g;
    }

    /// <summary>The symbol, its name, its jacks, the weights of plugged inputs.</summary>
    public void Draw(DrawingContext dc, PanelElement e, IReadOnlyDictionary<string, int> weights, bool selected, int globalScale = 1,
        Func<string, double?>? valueOf = null, IReadOnlyDictionary<string, string>? sources = null)
    {
        var s = SymbolShape.Of(e.Kind);
        var m = SymbolShape.Transform(e);
        // the symbol turns with the element; its writing is collected and drawn upright afterwards
        var texts = new List<(FormattedText Text, Point Centre)>();
        void T(string str, double size, Brush brush, Point at, double alignX = 0, bool isBold = false, bool isMono = false)
        {
            var t = Text(str, size, brush, isBold, isMono);
            texts.Add((t, m.Transform(new Point(at.X - alignX * t.Width + t.Width / 2, at.Y + t.Height / 2))));
        }
        dc.PushTransform(new MatrixTransform(m));
        var pen = selected ? Make(palette.Selection, 2.4) : ink;

        // input stubs and jacks
        foreach (var (at, entry) in s.Inputs)
        {
            var end = entry switch
            {
                Entry.Left => new Point(at.X + 14, at.Y),
                Entry.Top => new Point(at.X, InputEndTop(e.Kind)),
                _ => new Point(at.X, at.Y - 6),
            };
            dc.DrawLine(thin, at, end);
            dc.DrawEllipse(palette.Fill, thin, at, 2.6, 2.6);
        }
        // output stub and jack
        if (e.Type.HasOutput)
        {
            var outStart = new Point(s.Output.X - OutputStub(e.Kind), s.Output.Y);
            dc.DrawLine(thin, outStart, s.Output);
            dc.DrawEllipse(palette.Ink, null, s.Output, 3, 3);
        }

        switch (e.Kind)
        {
            case ElementKind.Integrator:
                dc.DrawRectangle(palette.Fill, pen, new Rect(14, 6, 8, 58));
                dc.DrawGeometry(palette.Fill, pen, Poly(new(22, 6), new(22, 64), new(66, 35)));
                T(globalScale == 1 ? $"k0={e.TimeScale}" : $"k0={e.TimeScale}×{globalScale}", 10, palette.Faint, new Point(50, -14));
                break;
            case ElementKind.Summer:
                dc.DrawGeometry(palette.Fill, pen, Poly(new(14, 6), new(14, 64), new(58, 35)));
                break;
            case ElementKind.Potentiometer:
                dc.DrawEllipse(palette.Fill, pen, new Point(30, 20), 19, 19);
                {
                    string dial = Parameter.Counter(e);
                    T(dial, dial.Length > 5 ? 9.5 : 11, palette.Ink, new Point(30, 13), 0.5, isMono: true);
                }
                break;
            case ElementKind.Multiplier:
                dc.DrawRectangle(palette.Fill, pen, new Rect(14, 4, 42, 48));
                T("×", 30, palette.Ink, new Point(35, 6), 0.5);
                break;
            case ElementKind.Function:
            {
                dc.DrawRectangle(palette.Fill, pen, new Rect(14, 4, 42, 48));
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(new Point(19, 34), false, false);
                    c.BezierTo(new Point(27, 34), new Point(29, 10), new Point(35, 10), true, true);
                    c.BezierTo(new Point(41, 10), new Point(44, 32), new Point(51, 18), true, true);
                }
                dc.DrawGeometry(null, thin, g);
                T("f(x)", 10.5, palette.Faint, new Point(35, 36), 0.5);
                T(e.Function ?? "", 10.5, palette.Faint, new Point(35, 58), 0.5);
                break;
            }
            case ElementKind.Comparator:
                dc.DrawRectangle(palette.Fill, pen, new Rect(14, 6, 52, 58));
                dc.DrawEllipse(palette.Ink, null, new Point(24, 18), 2.4, 2.4);
                dc.DrawEllipse(palette.Ink, null, new Point(24, 52), 2.4, 2.4);
                dc.DrawEllipse(palette.Ink, null, new Point(56, 35), 2.4, 2.4);
                T("a", 10, palette.Faint, new Point(29, 7));
                T("b", 10, palette.Faint, new Point(29, 50));
                T("c", 10, palette.Faint, new Point(45, 52));
                break;
            case ElementKind.Reference:
                dc.DrawEllipse(palette.Fill, pen, new Point(15, 15), 13, 13);
                T(e.Setting < 0 ? "−1" : "+1", 12, palette.Ink, new Point(15, 6.5), 0.5);
                break;
            case ElementKind.Generator:
            {
                dc.DrawRectangle(palette.Fill, pen, new Rect(14, 4, 42, 48));
                dc.DrawEllipse(palette.Fill, thin, new Point(35, 22), 13, 13);
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    switch (e.Waveform)
                    {
                        case Waveform.Sine:
                            c.BeginFigure(new Point(26, 22), false, false);
                            c.BezierTo(new Point(28, 12), new Point(33, 12), new Point(35, 22), true, true);
                            c.BezierTo(new Point(37, 32), new Point(42, 32), new Point(44, 22), true, true);
                            break;
                        case Waveform.Ramp:
                            c.BeginFigure(new Point(26, 29), false, false);
                            c.PolyLineTo([new Point(35, 15), new Point(35, 29), new Point(44, 15)], true, true);
                            break;
                        default:
                            c.BeginFigure(new Point(26, 29), false, false);
                            c.PolyLineTo([new Point(26, 15), new Point(35, 15), new Point(35, 29), new Point(44, 29), new Point(44, 15)], true, true);
                            break;
                    }
                }
                dc.DrawGeometry(null, thin, g);
                T(Hz(e.Frequency), 10.5, palette.Ink, new Point(35, 36), 0.5, isMono: true);
                T("A " + e.Setting.ToString("0.000", CultureInfo.InvariantCulture), 10, palette.Faint, new Point(35, 54), 0.5, isMono: true);
                break;
            }
            case ElementKind.Switch:
            {
                // a lever between two contacts: closed when on
                bool on = KeyOn(e, valueOf);
                dc.DrawEllipse(palette.Fill, pen, new Point(10, 18), 3.2, 3.2);
                dc.DrawEllipse(palette.Fill, pen, new Point(38, 18), 3.2, 3.2);
                dc.DrawLine(Make(selected ? palette.Selection : palette.Ink, 2.2), new Point(12, 17), on ? new Point(37, 15) : new Point(33, 4));
                T(on ? "+1" : OffText(e), 9.5, palette.Faint, new Point(44, 22), isMono: true);
                break;
            }
            case ElementKind.Button:
            {
                // a push button: the bar comes down onto the contacts while it is pressed
                bool on = KeyOn(e, valueOf);
                double bar = on ? 15 : 8;
                dc.DrawEllipse(palette.Fill, pen, new Point(10, 18), 3.2, 3.2);
                dc.DrawEllipse(palette.Fill, pen, new Point(38, 18), 3.2, 3.2);
                dc.DrawLine(Make(selected ? palette.Selection : palette.Ink, 2.2), new Point(8, bar), new Point(40, bar));
                dc.DrawLine(thin, new Point(24, bar), new Point(24, bar - 6));
                dc.DrawLine(thin, new Point(19, bar - 6), new Point(29, bar - 6));
                T(on ? "+1" : OffText(e), 9.5, palette.Faint, new Point(44, 22), isMono: true);
                break;
            }
            case ElementKind.Led:
            {
                // the colours mixed as the LED shows them, over a dark lens
                double C(string colour) => sources is not null && sources.TryGetValue(colour, out var src) && valueOf?.Invoke(src) is { } v
                    ? Math.Clamp(v, 0, 1) : 0;
                double cr = C("r"), cg = C("g"), cb = C("b");
                var centre = new Point(34, 28);
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(40, 40, 44)), pen, centre, 15, 15);
                if (cr + cg + cb > 0.004)
                {
                    double peak = Math.Max(cr, Math.Max(cg, cb));
                    var glow = Color.FromArgb((byte)(255 * Math.Min(1, 0.35 + peak)), (byte)(255 * cr / peak), (byte)(255 * cg / peak), (byte)(255 * cb / peak));
                    var brush = new RadialGradientBrush(glow, Color.FromArgb(0, glow.R, glow.G, glow.B)) { RadiusX = 0.5 + 0.4 * peak, RadiusY = 0.5 + 0.4 * peak };
                    dc.DrawEllipse(brush, null, centre, 15 + 6 * peak, 15 + 6 * peak);
                }
                foreach (var (c, y) in new[] { ("r", 14.0), ("g", 28.0), ("b", 42.0) })
                    T(c, 9, palette.Faint, new Point(9, y - 13));
                break;
            }
            case ElementKind.Lamp:
            {
                // one colour (the MAX1000's LEDs are blue-white): a lens that glows with its input
                double v = sources is not null && sources.TryGetValue("in", out var src) && valueOf?.Invoke(src) is { } x ? Math.Clamp(x, 0, 1) : 0;
                var centre = new Point(26, 15);
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(40, 40, 44)), pen, centre, 10, 10);
                if (v > 0.004)
                {
                    var glow = Color.FromArgb((byte)(255 * Math.Min(1, 0.35 + v)), 120, 190, 255);
                    var brush = new RadialGradientBrush(glow, Color.FromArgb(0, glow.R, glow.G, glow.B)) { RadiusX = 0.5 + 0.4 * v, RadiusY = 0.5 + 0.4 * v };
                    dc.DrawEllipse(brush, null, centre, 10 + 5 * v, 10 + 5 * v);
                }
                break;
            }
            case ElementKind.Input:
                dc.DrawEllipse(palette.Fill, pen, new Point(15, 15), 11, 11);
                dc.DrawEllipse(palette.Ink, null, new Point(15, 15), 3.5, 3.5);
                T(e.Setting.ToString("+0.000;−0.000", CultureInfo.InvariantCulture), 10, palette.Faint, new Point(29, 17), isMono: true);
                break;
            case ElementKind.Accel:
            {
                // the chip, with an arrow along its axis (Z: out of the board); the reading, else the SIM value
                dc.DrawRectangle(palette.Fill, pen, new Rect(4, 4, 22, 22));
                var arrow = new Pen(palette.Ink, 1.6);
                switch (e.Name)
                {
                    case "AX":
                        dc.DrawLine(arrow, new Point(8, 15), new Point(22, 15));
                        dc.DrawLine(arrow, new Point(22, 15), new Point(18, 11.5));
                        dc.DrawLine(arrow, new Point(22, 15), new Point(18, 18.5));
                        break;
                    case "AY":
                        dc.DrawLine(arrow, new Point(15, 22), new Point(15, 8));
                        dc.DrawLine(arrow, new Point(15, 8), new Point(11.5, 12));
                        dc.DrawLine(arrow, new Point(15, 8), new Point(18.5, 12));
                        break;
                    default:
                        dc.DrawEllipse(null, arrow, new Point(15, 15), 6, 6);
                        dc.DrawEllipse(palette.Ink, null, new Point(15, 15), 2, 2);
                        break;
                }
                double a = valueOf?.Invoke(e.Name) ?? e.Setting;
                T(a.ToString("+0.000;−0.000", CultureInfo.InvariantCulture), 10, palette.Faint, new Point(29, 17), isMono: true);
                break;
            }
        }

        // weights at plugged inputs (as written in the classic symbol)
        if (e.Kind is ElementKind.Integrator or ElementKind.Summer)
        {
            double x = e.Kind == ElementKind.Integrator ? 25 : 17;
            for (int i = 0; i < 4; i++)
                if (weights.TryGetValue($"in{i + 1}", out int w))
                    T(w.ToString(CultureInfo.InvariantCulture), 9.5, palette.Faint, new Point(x, 14 * (i + 1) - 7));
            if (e.Kind == ElementKind.Integrator && weights.TryGetValue("ic", out int wi) && wi != 1)
                T($"IC·{wi}", 9.5, palette.Faint, new Point(44, 0));
            else if (e.Kind == ElementKind.Integrator)
                T("IC", 9.5, palette.Faint, new Point(44, 0));
        }
        if (e.Kind == ElementKind.Comparator)
            foreach (var (port, at) in new[] { ("a", new Point(4, 6)), ("b", new Point(4, 54)), ("c", new Point(44, 59)) })
                if (weights.TryGetValue(port, out int w) && w != 1)
                    T(w.ToString(CultureInfo.InvariantCulture), 9.5, palette.Faint, at);

        // the switch in the comparator: drawn last, over the dots
        if (e.Kind == ElementKind.Comparator)
        {
            dc.DrawLine(thin, new Point(56, 35), new Point(26, 20));
            dc.DrawLine(thin, new Point(56, 35), new Point(66, 35));
        }

        dc.Pop();
        foreach (var (t, c) in texts)
            dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y - t.Height / 2));

        // name above the symbol, the user's label below potentiometers (upright, whatever the rotation)
        var b = SymbolShape.Bounds(e);
        DrawText(dc, e.Name, 11, selected ? palette.Selection : palette.Ink, new Point(b.X + 2, b.Y - 15), isBold: true);
        if (e.Kind == ElementKind.Potentiometer && !string.IsNullOrWhiteSpace(e.Label))
            DrawText(dc, e.Label! + (Parameter.HasRange(e) && !string.IsNullOrWhiteSpace(e.Unit) ? $" [{e.Unit}]" : ""), 10.5, palette.Faint, new Point(b.X + b.Width / 2, b.Bottom), 0.5);
    }

    /// <summary>A frequency the way a generator's dial shows it.</summary>
    public static string Hz(double f) => f switch
    {
        >= 1000 => (f / 1000).ToString(f >= 10_000 ? "0.00" : "0.000", CultureInfo.InvariantCulture) + " kHz",
        >= 100 => f.ToString("0.0", CultureInfo.InvariantCulture) + " Hz",
        >= 10 => f.ToString("0.00", CultureInfo.InvariantCulture) + " Hz",
        _ => f.ToString("0.000", CultureInfo.InvariantCulture) + " Hz",
    };

    /// <summary>A switch or button is on: the machine's value when there is one (the board's pins), else its setting.</summary>
    private static bool KeyOn(PanelElement e, Func<string, double?>? valueOf) =>
        valueOf?.Invoke(e.Name) is { } v ? v > 0.5 : e.Setting > 0;

    private static string OffText(PanelElement e) => e.OffValue < 0 ? "−1" : "0";

    private static double InputEndTop(ElementKind kind) => kind == ElementKind.Integrator ? 18 : 6;

    private static double OutputStub(ElementKind kind) => kind switch
    {
        ElementKind.Integrator => 14,
        ElementKind.Summer => 12,
        ElementKind.Potentiometer => 13,
        ElementKind.Multiplier or ElementKind.Function or ElementKind.Generator => 14,
        ElementKind.Comparator => 24,
        ElementKind.Reference => 22,
        ElementKind.Input or ElementKind.Accel => 30,
        ElementKind.Switch or ElementKind.Button => 19,
        _ => 10,
    };

    /// <summary>Where the overload lamp sits on a symbol.</summary>
    public static Point LampOf(ElementKind kind) => kind switch
    {
        ElementKind.Integrator => new(52, 17),
        ElementKind.Summer => new(44, 19),
        ElementKind.Potentiometer => new(44, 6),
        ElementKind.Comparator => new(60, 12),
        _ => new(50, 10),
    };
}
