using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AnalogComputer.Engine;
using AnalogComputer.Panel;

namespace AnalogComputer.Ide;

public enum JackKind { Input, InitialCondition, Output, Scope }

/// <summary>A jack on the rack: an input of an element, one of its bused outputs (Index 0..), or a scope channel (Index 0..3).</summary>
public sealed record RackJack(string Element, string Port, JackKind Kind, Point At, int Index);

/// <summary>One module's place on the patch panel; Type is null for a scope channel.</summary>
public sealed record RackSlot(string Element, ElementType? Type, Rect Bounds);

public sealed record RackField(string Title, Rect Bounds, Color Top, Color Bottom);

/// <summary>
/// The rack's patch panel (design 6.8): a fixed place for every module of the machine, grouped in coloured
/// fields as on the classic machines. Each module has its input jacks and three bused output jacks
/// (potentiometers two); the scope's four channels have a jack each.
/// </summary>
public sealed class RackLayout
{
    public const double SlotWidth = 44, Pitch = 24, AmpHeight = 248, PotHeight = 150, Header = 24, Pad = 6, Gap = 10, Margin = 16;
    public const double JackRadius = 7.5;

    public List<RackField> Fields { get; } = [];
    public List<RackSlot> Slots { get; } = [];
    public List<RackJack> Jacks { get; } = [];
    public Size Size { get; private set; }

    private readonly Dictionary<string, RackSlot> slotOf = [];
    private readonly Dictionary<(string, string), RackJack> inputOf = [];
    private readonly Dictionary<string, List<RackJack>> outputsOf = [];

    public static int Outputs(ElementKind kind) => kind == ElementKind.Potentiometer ? 2 : 3;

    public static RackLayout Build(PanelDocument doc)
    {
        var l = new RackLayout();
        var cap = doc.Capacity;
        int refs = Math.Max(4, doc.Elements.Where(e => e.Kind == ElementKind.Reference).Select(e => e.Number).DefaultIfEmpty(0).Max());
        static Color C(string s) => Retro.C(s);
        var amp = (C("#4A6886"), C("#33506C"));
        var sum = (C("#5A7444"), C("#425A30"));
        var pot = (C("#7A6544"), C("#5A4A30"));
        var non = (C("#6E4F6E"), C("#523A52"));
        var src = (C("#55595E"), C("#3A3D41"));
        var inp = (C("#3F6466"), C("#2C4A4C"));
        var sco = (C("#3E444B"), C("#262A2F"));
        double y = Margin, width = 0;
        void Row(double height, params (string Title, ElementType? Type, int First, int Count, (Color, Color) Colors)[] fields)
        {
            double x = Margin;
            foreach (var f in fields)
            {
                var r = new Rect(x, y, f.Count * SlotWidth + 2 * Pad, Header + height + Pad);
                l.Fields.Add(new RackField(f.Title, r, f.Colors.Item1, f.Colors.Item2));
                for (int i = 0; i < f.Count; i++)
                {
                    string name = f.Type is { } t ? t.Prefix + (f.First + i) : PanelPalette.ChannelName(i);
                    var slot = new RackSlot(f.Type is null ? "" : name, f.Type, new Rect(r.X + Pad + i * SlotWidth, r.Y + Header, SlotWidth, height));
                    l.Slots.Add(slot);
                    if (f.Type is null)
                        l.Add(new RackJack("", name, JackKind.Scope, new Point(slot.Bounds.X + SlotWidth / 2, slot.Bounds.Y + 74), i));
                    else
                        l.AddJacks(slot, f.Type);
                }
                x = r.Right + Gap;
            }
            width = Math.Max(width, x - Gap + Margin);
            y += Header + height + Pad + Gap;
        }
        Row(AmpHeight, ("INTEGRATORS", ElementType.Integrator, 1, cap.Integrators, amp), ("MULTIPLIERS", ElementType.Multiplier, 1, cap.Multipliers, non),
            ("FUNCTIONS", ElementType.Function, 1, cap.Functions, non));
        Row(AmpHeight, ("SUMMERS  1 – 16", ElementType.Summer, 1, Math.Min(16, cap.Summers), sum), ("COMPARATORS", ElementType.Comparator, 1, cap.Comparators, non),
            ("REFERENCES", ElementType.Reference, 1, refs, src));
        Row(AmpHeight, ("SUMMERS  17 – 32", ElementType.Summer, 17, Math.Max(0, cap.Summers - 16), sum), ("GENERATORS", ElementType.Generator, 1, cap.Generators, src),
            ("ANALOG INPUTS", ElementType.Input, 0, cap.Inputs, inp), ("SCOPE", null, 0, 4, sco));
        int half = (cap.Potentiometers + 1) / 2;
        Row(PotHeight, ($"COEFFICIENT POTENTIOMETERS  1 – {half}", ElementType.Potentiometer, 1, half, pot));
        Row(PotHeight, ($"COEFFICIENT POTENTIOMETERS  {half + 1} – {cap.Potentiometers}", ElementType.Potentiometer, half + 1, cap.Potentiometers - half, pot));
        l.Size = new Size(width, y - Gap + Margin);
        return l;
    }

    private void Add(RackJack j)
    {
        Jacks.Add(j);
        if (j.Kind == JackKind.Output)
        {
            if (!outputsOf.TryGetValue(j.Element, out var list))
                outputsOf[j.Element] = list = [];
            list.Add(j);
        }
        else if (j.Kind != JackKind.Scope)
        {
            inputOf[(j.Element, j.Port)] = j;
        }
    }

    /// <summary>Whether an input of this kind has a weight tag (1 or 10) beside its jack.</summary>
    public static bool Tagged(ElementKind kind) => kind is ElementKind.Integrator or ElementKind.Summer or ElementKind.Comparator;

    private void AddJacks(RackSlot slot, ElementType type)
    {
        slotOf[slot.Element] = slot;
        var b = slot.Bounds;
        double xin = b.X + (Tagged(type.Kind) ? 28 : SlotWidth / 2), xout = b.X + SlotWidth / 2;
        if (type.Kind == ElementKind.Potentiometer)
        {
            Add(new RackJack(slot.Element, "in", JackKind.Input, new Point(xout, b.Y + 88), 0));
            for (int k = 0; k < 2; k++)
                Add(new RackJack(slot.Element, "out", JackKind.Output, new Point(xout, b.Y + 112 + k * Pitch), k));
            return;
        }
        for (int i = 0; i < type.Ports.Length; i++)
        {
            var p = type.Ports[i];
            if (p.Name == "ic")
                Add(new RackJack(slot.Element, "ic", JackKind.InitialCondition, new Point(xin, b.Y + 150), 0));
            else
                Add(new RackJack(slot.Element, p.Name, JackKind.Input, new Point(xin, b.Y + 50 + i * Pitch), 0));
        }
        for (int k = 0; k < 3; k++)
            Add(new RackJack(slot.Element, "out", JackKind.Output, new Point(xout, b.Y + 186 + k * Pitch), k));
    }

    public RackSlot? Slot(string element) => slotOf.GetValueOrDefault(element);

    public RackJack? Input(string element, string port) => inputOf.GetValueOrDefault((element, port));

    public IReadOnlyList<RackJack> OutputsOf(string element) => outputsOf.TryGetValue(element, out var l) ? l : [];

    public RackJack Scope(int channel) => Jacks.First(j => j.Kind == JackKind.Scope && j.Index == channel);

    public RackJack? JackAt(Point p) => Jacks.FirstOrDefault(j => (j.At - p).Length <= JackRadius + 2);

    public RackSlot? SlotAt(Point p) => Slots.FirstOrDefault(s => s.Bounds.Contains(p));

    /// <summary>The weight tag left of a weighted input jack.</summary>
    public static Rect WeightTag(RackJack j) => new(j.At.X - 26, j.At.Y - 7, 15, 14);

    /// <summary>The ±1 switch of a reference.</summary>
    public static Rect SignSwitch(RackSlot s) => new(s.Bounds.X + 10, s.Bounds.Y + 46, 24, 44);

    public static Rect NamePlate(RackSlot s) => new(s.Bounds.X + 2, s.Bounds.Y + 2, SlotWidth - 4, 17);

    public static Point LampOf(RackSlot s) => new(s.Bounds.X + SlotWidth / 2, s.Bounds.Y + 29);

    public static Point DialOf(RackSlot s) => new(s.Bounds.X + SlotWidth / 2, s.Bounds.Y + 38);
}

/// <summary>A patch cable on the rack: a cord of the patch, or a scope channel's lead (Wire null, Channel 0..3).</summary>
public sealed record Cable(Wire? Wire, int Channel, string Source, Point From, Point To, int Stack, Color Color, Geometry Path);

/// <summary>
/// The second view of a patch (design 6.8): the machine as a rack of modules with banana jacks, the patch as
/// sagging cables. The same document as the patch editor; every change here is a change there.
/// </summary>
public sealed class RackView : FrameworkElement
{
    private PanelDocument document = new();
    private Snapshot? snapshot;
    private RackLayout layout = RackLayout.Build(new PanelDocument());
    private List<Cable> cables = [];
    private DrawingGroup? panel;
    private bool stale = true;

    private enum DragMode { None, FromOutput, ToInput, ToScope }
    private DragMode drag;
    private string? dragSource;
    private (string Element, string Port) dragTarget;
    private int dragChannel;
    private Point dragAnchor;
    private Point mouse;
    private RackJack? hoverJack;
    private string? probed;

    public RackView()
    {
        Focusable = true;
        FocusVisualStyle = null;
    }

    /// <summary>The patch editor: its value computation, wheel and menus are shared.</summary>
    public PanelView? Editor { get; set; }

    public PanelDocument Document
    {
        get => document;
        set
        {
            document = value;
            Rebuild();
        }
    }

    public Snapshot? Snapshot
    {
        get => snapshot;
        set
        {
            snapshot = value;
            if (IsVisible)
                InvalidateVisual();
        }
    }

    /// <summary>The module on the voltmeter (outlined in amber).</summary>
    public string? Addressed { get; set; }

    public event Action? Changing;
    public event Action? Changed;
    public event Action<string>? Message;
    public event Action<string?>? Probe;
    public event Action<string>? Address;

    public RackLayout Layout
    {
        get
        {
            Update();
            return layout;
        }
    }

    public IReadOnlyList<Cable> Cables
    {
        get
        {
            Update();
            return cables;
        }
    }

    /// <summary>The document changed: the panel is drawn again at the next frame.</summary>
    public void Rebuild()
    {
        stale = true;
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void Update()
    {
        if (!stale)
            return;
        stale = false;
        layout = RackLayout.Build(document);
        cables = BuildCables();
        panel = null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Update();
        return layout.Size;
    }

    private void Change(Action apply)
    {
        Changing?.Invoke();
        apply();
        Changed?.Invoke();
        Rebuild();
    }

    // ---- cables ------------------------------------------------------------------------------------

    private static readonly Color[] CableColors = [Retro.C("#E8B923"), Retro.C("#C0392B"), Retro.C("#2B6CB0"), Retro.C("#26282B")];

    /// <summary>Cords come in lengths, as on the machines: short yellow, red, blue, long black.</summary>
    public static Color CableColor(double length) =>
        length < 140 ? CableColors[0] : length < 320 ? CableColors[1] : length < 640 ? CableColors[2] : CableColors[3];

    /// <summary>A hanging cable: a curve that sags more the longer it is.</summary>
    public static (Point A, Point B, Point C, Point D) Curve(Point from, Point to)
    {
        double len = (to - from).Length, sag = 22 + 0.2 * len;
        return (from, new Point(from.X, from.Y + sag), new Point(to.X, to.Y + sag), to);
    }

    private static Geometry PathOf(Point from, Point to)
    {
        var (a, b, c, d) = Curve(from, to);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(a, false, false);
            ctx.BezierTo(b, c, d, true, true);
        }
        g.Freeze();
        return g;
    }

    private List<Cable> BuildCables()
    {
        var list = new List<Cable>();
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        Point? Next(string source, out int stack)
        {
            stack = 0;
            var outs = layout.OutputsOf(source);
            if (outs.Count == 0)
                return null;
            int k = used.GetValueOrDefault(source);
            used[source] = k + 1;
            stack = k / outs.Count;
            return outs[k % outs.Count].At;
        }
        foreach (var w in document.Wires)
        {
            if (layout.Input(w.To, w.Port) is not { } to || Next(w.From, out int stack) is not { } from)
                continue;
            list.Add(new Cable(w, -1, w.From, from, to.At, stack, CableColor((to.At - from).Length), PathOf(from, to.At)));
        }
        for (int ch = 0; ch < 4; ch++)
        {
            if (document.Scope.Channels[ch] is not { } src || Next(src, out int stack) is not { } from)
                continue;
            var to = layout.Scope(ch).At;
            list.Add(new Cable(null, ch, src, from, to, stack, CableColor((to - from).Length), PathOf(from, to)));
        }
        return list;
    }

    private Cable? CableAt(Point p)
    {
        for (int i = cables.Count - 1; i >= 0; i--)
        {
            var (a, b, c, d) = Curve(cables[i].From, cables[i].To);
            Point prev = a;
            for (int k = 1; k <= 24; k++)
            {
                double t = k / 24.0, u = 1 - t;
                var q = new Point(u * u * u * a.X + 3 * u * u * t * b.X + 3 * u * t * t * c.X + t * t * t * d.X,
                                  u * u * u * a.Y + 3 * u * u * t * b.Y + 3 * u * t * t * c.Y + t * t * t * d.Y);
                if (Distance(p, prev, q) <= 5)
                    return cables[i];
                prev = q;
            }
        }
        return null;
    }

    private static double Distance(Point p, Point a, Point b)
    {
        var ab = b - a;
        double len = ab.LengthSquared;
        double t = len == 0 ? 0 : Math.Clamp(Vector.Multiply(p - a, ab) / len, 0, 1);
        return (p - (a + t * ab)).Length;
    }

    // ---- drawing -----------------------------------------------------------------------------------

    private double Dip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    protected override void OnRender(DrawingContext dc)
    {
        Update();
        panel ??= DrawPanel();
        dc.DrawDrawing(panel);
        var s = snapshot;
        // overload lamps of the modules in use
        foreach (var slot in layout.Slots)
        {
            if (slot.Type is not { } t || t.Kind is ElementKind.Potentiometer or ElementKind.Reference or ElementKind.Input || document.Find(slot.Element) is null)
                continue;
            Retro.Lamp(dc, RackLayout.LampOf(slot), 4.5, Retro.LampRed, s is not null && s.Overloaded(slot.Element));
        }
        if (Addressed is { } a && layout.Slot(a) is { } sel)
        {
            var r = sel.Bounds;
            r.Inflate(-1, -1);
            dc.DrawRoundedRectangle(null, Retro.Pen(Retro.C("#FFB000"), 1.6), r, 4, 4);
        }
        DrawCables(dc);
        if (drag != DragMode.None)
        {
            var color = Retro.C("#E8B923");
            dc.DrawGeometry(null, new Pen(Retro.Solid(color), 5) { DashStyle = new DashStyle([0.4, 1.8], 0), StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, DashCap = PenLineCap.Round },
                PathOf(dragAnchor, mouse));
            Retro.Plug(dc, mouse, color);
        }
        if (hoverJack is { } h)
            dc.DrawEllipse(null, Retro.Pen(Retro.C("#FFD27A"), 1.6), h.At, RackLayout.JackRadius + 3, RackLayout.JackRadius + 3);
    }

    private void DrawCables(DrawingContext dc)
    {
        var shadowWide = Retro.Pen(Retro.Alpha(Colors.Black, 0.14), 10);
        var shadow = Retro.Pen(Retro.Alpha(Colors.Black, 0.26), 6);
        foreach (var c in cables)
        {
            dc.PushTransform(new TranslateTransform(5, 9));
            dc.DrawGeometry(null, shadowWide, c.Path);
            dc.DrawGeometry(null, shadow, c.Path);
            dc.Pop();
        }
        foreach (var c in cables)
        {
            dc.DrawGeometry(null, Retro.Pen(Retro.Darken(c.Color, 0.35), 6.5), c.Path);
            dc.DrawGeometry(null, Retro.Pen(c.Color, 5), c.Path);
            dc.PushTransform(new TranslateTransform(-0.8, -1.4));
            dc.DrawGeometry(null, Retro.Pen(Retro.Alpha(Retro.Lighten(c.Color, 0.6), 0.7), 1.4), c.Path);
            dc.Pop();
        }
        // plugs on top; a stacked plug sits a little higher on the one below
        foreach (var c in cables.OrderBy(c => c.Stack))
        {
            var lift = new Vector(-2.5 * c.Stack, -3 * c.Stack);
            Retro.Plug(dc, c.From + lift, c.Color);
            Retro.Plug(dc, c.To, c.Color);
        }
    }

    private static readonly Color Cream = Retro.C("#F1EAD6");

    private DrawingGroup DrawPanel()
    {
        var g = new DrawingGroup();
        using (var dc = g.Open())
        {
            double dip = Dip;
            var size = layout.Size;
            dc.DrawRectangle(Retro.Vertical(Retro.C("#2B2F33"), Retro.C("#1A1C1F")), null, new Rect(size));
            foreach (var p in new[] { new Point(7, 7), new Point(size.Width - 7, 7), new Point(7, size.Height - 7), new Point(size.Width - 7, size.Height - 7) })
                Retro.Screw(dc, p);
            foreach (var f in layout.Fields)
            {
                Retro.Plate(dc, f.Bounds, f.Top, f.Bottom, 6);
                var t = Retro.Text(f.Title, 13, Cream, dip);
                dc.DrawText(t, new Point(f.Bounds.X + (f.Bounds.Width - t.Width) / 2, f.Bounds.Y + 4));
            }
            foreach (var slot in layout.Slots)
                DrawSlot(dc, slot, dip);
            foreach (var j in layout.Jacks)
            {
                var collar = j.Kind switch
                {
                    JackKind.Output => Retro.C("#B3261E"),
                    JackKind.InitialCondition => Retro.C("#D9A400"),
                    JackKind.Scope => ((SolidColorBrush)ScopeView.TraceBrush(j.Index)).Color,
                    _ => Retro.C("#161616"),
                };
                Retro.Jack(dc, j.At, collar, RackLayout.JackRadius);
                if (j.Kind is JackKind.Input or JackKind.InitialCondition && layout.Slot(j.Element)?.Type is { } ty && RackLayout.Tagged(ty.Kind))
                    DrawTag(dc, j, dip);
            }
            // modules not on the panel yet are dimmed; a cable plugged into one puts it on the panel
            foreach (var slot in layout.Slots)
                if (slot.Type is not null && document.Find(slot.Element) is null)
                    dc.DrawRectangle(Retro.Solid(Retro.Alpha(Colors.Black, 0.22)), null, slot.Bounds);
        }
        g.Freeze();
        return g;
    }

    private void DrawTag(DrawingContext dc, RackJack j, double dip)
    {
        // the tag shows the plugged cable's weight; an open jack's tag stays dark
        var r = RackLayout.WeightTag(j);
        var w = document.WireAt(j.Element, j.Port);
        if (w is null)
        {
            dc.DrawRoundedRectangle(Retro.Solid(Retro.Alpha(Colors.Black, 0.28)), null, r, 2, 2);
            if (j.Kind == JackKind.InitialCondition)
            {
                var ic = Retro.Text("IC", 9, Retro.Alpha(Cream, 0.7), dip);
                dc.DrawText(ic, new Point(r.X + (r.Width - ic.Width) / 2, r.Y + (r.Height - ic.Height) / 2));
            }
            return;
        }
        dc.DrawRoundedRectangle(Retro.Vertical(Retro.C("#EDE6D2"), Retro.C("#C9C1AA")), Retro.Pen(Retro.Alpha(Colors.Black, 0.5), 0.6), r, 2, 2);
        var t = Retro.Text(w.Weight.ToString(CultureInfo.InvariantCulture), 10.5, w.Weight == 10 ? Retro.C("#B3261E") : Retro.C("#2B2A26"), dip);
        dc.DrawText(t, new Point(r.X + (r.Width - t.Width) / 2, r.Y + (r.Height - t.Height) / 2));
    }

    private void DrawSlot(DrawingContext dc, RackSlot slot, double dip)
    {
        var b = slot.Bounds;
        var el = slot.Type is null ? null : document.Find(slot.Element);
        // separators between the modules
        dc.DrawLine(Retro.Pen(Retro.Alpha(Colors.Black, 0.25), 1), new Point(b.Right - 0.5, b.Y + 4), new Point(b.Right - 0.5, b.Bottom - 4));
        dc.DrawLine(Retro.Pen(Retro.Alpha(Colors.White, 0.08), 1), new Point(b.Right + 0.5, b.Y + 4), new Point(b.Right + 0.5, b.Bottom - 4));
        void Center(string s, double size, Color color, double y, Typeface? face = null)
        {
            var t = Retro.Text(s, size, color, dip, face);
            dc.DrawText(t, new Point(b.X + (b.Width - t.Width) / 2, y));
        }
        if (slot.Type is null)
        {
            // a scope channel: its letter in the trace's colour
            int ch = layout.Jacks.First(j => j.Kind == JackKind.Scope && slot.Bounds.Contains(j.At)).Index;
            Center(PanelPalette.ChannelName(ch), 22, ((SolidColorBrush)ScopeView.TraceBrush(ch)).Color, b.Y + 22);
            Center(document.Scope.Channels[ch] ?? "—", 11, Cream, b.Y + 92);
            return;
        }
        var plate = RackLayout.NamePlate(slot);
        dc.DrawRoundedRectangle(Retro.Solid(Retro.Alpha(Colors.Black, el is null ? 0.15 : 0.35)), null, plate, 2, 2);
        Center(slot.Element, 12.5, el is null ? Retro.Alpha(Cream, 0.55) : Cream, b.Y + 3);
        var kind = slot.Type.Kind;
        if (kind is not (ElementKind.Potentiometer or ElementKind.Reference or ElementKind.Input) && el is null)
            Retro.Lamp(dc, RackLayout.LampOf(slot), 4.5, Retro.LampRed, false);
        switch (kind)
        {
            case ElementKind.Integrator:
                Center(el is null ? "k0" : $"k0 {el.TimeScale}", 10, Cream, b.Y + 160);
                break;
            case ElementKind.Multiplier:
                Center("×", 30, Retro.Alpha(Cream, 0.8), b.Y + 100, Retro.Light);
                break;
            case ElementKind.Function:
                Center("f(x)", 13, Retro.Alpha(Cream, 0.85), b.Y + 104);
                if (el?.Function is { } fn)
                    Center(fn.Length > 9 ? fn[..9] : fn, 9, Cream, b.Y + 124, Retro.Mono);
                break;
            case ElementKind.Comparator:
                Center("a b c", 10, Retro.Alpha(Cream, 0.7), b.Y + 132);
                break;
            case ElementKind.Reference:
            {
                // a toggle switch: up +1, down −1
                var sw = RackLayout.SignSwitch(slot);
                bool minus = el is { Setting: < 0 };
                Center("+1", 10, Cream, sw.Y - 1);
                Center("−1", 10, Cream, sw.Bottom - 12);
                var c = new Point(sw.X + sw.Width / 2, sw.Y + sw.Height / 2);
                dc.DrawEllipse(Retro.Metal, Retro.Pen(Retro.Alpha(Colors.Black, 0.6), 0.8), c, 7, 7);
                var tip = new Point(c.X, c.Y + (minus ? 13 : -13));
                dc.DrawLine(Retro.Pen(Retro.C("#C9CDD2"), 4.5), c, tip);
                dc.DrawEllipse(Retro.Metal, null, tip, 3.4, 3.4);
                if (el is null)
                    Center("off", 9, Retro.Alpha(Cream, 0.6), b.Y + 128);
                break;
            }
            case ElementKind.Generator:
            {
                var e = el ?? new PanelElement { Name = slot.Element, Kind = kind, Frequency = 1, Setting = 0.8 };
                var g = new StreamGeometry();
                var c = new Point(b.X + b.Width / 2, b.Y + 60);
                using (var ctx = g.Open())
                {
                    switch (e.Waveform)
                    {
                        case Waveform.Sine:
                            ctx.BeginFigure(new Point(c.X - 12, c.Y), false, false);
                            ctx.BezierTo(new Point(c.X - 9, c.Y - 12), new Point(c.X - 3, c.Y - 12), c, true, true);
                            ctx.BezierTo(new Point(c.X + 3, c.Y + 12), new Point(c.X + 9, c.Y + 12), new Point(c.X + 12, c.Y), true, true);
                            break;
                        case Waveform.Ramp:
                            ctx.BeginFigure(new Point(c.X - 12, c.Y + 8), false, false);
                            ctx.PolyLineTo([new Point(c.X, c.Y - 8), new Point(c.X, c.Y + 8), new Point(c.X + 12, c.Y - 8)], true, true);
                            break;
                        default:
                            ctx.BeginFigure(new Point(c.X - 12, c.Y + 8), false, false);
                            ctx.PolyLineTo([new Point(c.X - 12, c.Y - 8), new Point(c.X, c.Y - 8), new Point(c.X, c.Y + 8), new Point(c.X + 12, c.Y + 8), new Point(c.X + 12, c.Y - 8)], true, true);
                            break;
                    }
                }
                g.Freeze();
                dc.DrawGeometry(null, Retro.Pen(Retro.C("#9FFFC4"), 1.4), g);
                string hz = SymbolPainter.Hz(e.Frequency);
                int sp = hz.IndexOf(' ');
                Center(hz[..sp], 11, Cream, b.Y + 80, Retro.Mono);
                Center(hz[(sp + 1)..], 10, Retro.Alpha(Cream, 0.8), b.Y + 94);
                Center("A " + e.Setting.ToString("0.00", CultureInfo.InvariantCulture), 10, Retro.Alpha(Cream, 0.8), b.Y + 116);
                break;
            }
            case ElementKind.Input:
            {
                double v = el?.Setting ?? 0;
                var win = new Rect(b.X + 3, b.Y + 50, b.Width - 6, 18);
                Retro.Recess(dc, win, Retro.C("#101214"), 2);
                Center(v.ToString("+0.00;−0.00;0.00", CultureInfo.InvariantCulture), 11, Retro.C("#F3F0E6"), win.Y + 2, Retro.Mono);
                Center("XADC", 9, Retro.Alpha(Cream, 0.6), b.Y + 76);
                break;
            }
            case ElementKind.Potentiometer:
            {
                // a ten-turn dial and its counter
                double a = el?.Setting ?? 0;
                Retro.Knob(dc, RackLayout.DialOf(slot), 14, a * 3600 % 360);
                var win = new Rect(b.X + 3, b.Y + 56, b.Width - 6, 17);
                Retro.Recess(dc, win, Retro.C("#101214"), 2);
                Center(el is null ? "-----" : a.ToString("0.000", CultureInfo.InvariantCulture), 11, Retro.C("#F3F0E6"), win.Y + 1.5, Retro.Mono);
                if (el?.Label is { } label && !string.IsNullOrWhiteSpace(label))
                    Center(label.Length > 8 ? label[..8] : label, 9, Retro.Alpha(Cream, 0.75), b.Bottom - 2);
                break;
            }
        }
    }

    // ---- mouse ---------------------------------------------------------------------------------------

    private PanelElement Ensure(string name)
    {
        if (document.Find(name) is { } e)
            return e;
        var type = layout.Slot(name)?.Type ?? throw new PatchException($"the machine has no {name}");
        // on the patch editor the new symbol goes where nothing is yet
        var size = SymbolShape.Of(type.Kind).Size;
        for (double y = 40; ; y += 110)
            for (double x = 40; x <= 1240; x += 120)
            {
                var r = new Rect(x - 25, y - 30, size.Width + 50, size.Height + 60);
                if (document.Elements.All(o => !SymbolShape.Bounds(o).IntersectsWith(r)))
                {
                    var added = document.Add(type, x, y, name);
                    if (type.Kind == ElementKind.Reference)
                        added.Setting = 1;
                    return added;
                }
            }
    }

    private void Plug(string from, string to, string port)
    {
        int weight = document.WireAt(to, port)?.Weight ?? 1;
        Change(() =>
        {
            Ensure(from);
            Ensure(to);
            document.Connect(from, to, port, weight);
        });
        Message?.Invoke($"cable {from} → {to}.{port}");
    }

    private void SetChannel(string source, int channel)
    {
        Change(() =>
        {
            Ensure(source);
            var chs = document.Scope.Channels;
            for (int i = 0; i < 4; i++)
                if (chs[i] == source)
                    chs[i] = null;
            chs[channel] = source;
        });
        Message?.Invoke($"{source} on scope channel {PanelPalette.ChannelName(channel)}");
    }

    /// <summary>A press of the left button at a point of the panel (the mouse, or the self-test).</summary>
    public void Down(Point p, int clicks)
    {
        Update();
        mouse = p;
        if (layout.JackAt(p) is { } j)
        {
            switch (j.Kind)
            {
                case JackKind.Output:
                    Start(DragMode.FromOutput, j.Element, j.At);
                    break;
                case JackKind.Input or JackKind.InitialCondition:
                    if (document.WireAt(j.Element, j.Port) is { } w)
                    {
                        // pull the cable out and carry it: drop it on another jack, or anywhere to leave it out
                        Change(() => document.Wires.Remove(w));
                        Start(DragMode.FromOutput, w.From, layout.OutputsOf(w.From).FirstOrDefault()?.At ?? j.At);
                        Message?.Invoke($"cable {w.From} → {j.Element}.{j.Port} pulled");
                    }
                    else
                    {
                        Start(DragMode.ToInput, null, j.At);
                        dragTarget = (j.Element, j.Port);
                    }
                    break;
                case JackKind.Scope:
                    if (document.Scope.Channels[j.Index] is { } src)
                    {
                        Change(() => document.Scope.Channels[j.Index] = null);
                        Start(DragMode.FromOutput, src, layout.OutputsOf(src).FirstOrDefault()?.At ?? j.At);
                        Message?.Invoke($"{src} off scope channel {PanelPalette.ChannelName(j.Index)}");
                    }
                    else
                    {
                        Start(DragMode.ToScope, null, j.At);
                        dragChannel = j.Index;
                    }
                    break;
            }
            return;
        }
        var tagged = layout.Jacks.FirstOrDefault(q => q.Kind is JackKind.Input or JackKind.InitialCondition
            && layout.Slot(q.Element)?.Type is { } t && RackLayout.Tagged(t.Kind) && RackLayout.WeightTag(q).Contains(p));
        if (tagged is not null)
        {
            if (document.WireAt(tagged.Element, tagged.Port) is { } w)
            {
                Change(() => document.Connect(w.From, w.To, w.Port, w.Weight == 10 ? 1 : 10));
                Message?.Invoke($"{w.To}.{w.Port}: weight {(w.Weight == 10 ? 1 : 10)}");
            }
            else
            {
                Message?.Invoke($"{tagged.Element}.{tagged.Port}: plug a cable first, then set its weight");
            }
            return;
        }
        if (layout.SlotAt(p) is { Type: { Kind: ElementKind.Reference } } rs && RackLayout.SignSwitch(rs).Contains(p))
        {
            Change(() =>
            {
                var r = Ensure(rs.Element);
                r.Setting = r.Setting < 0 ? 1 : -1;
            });
            Message?.Invoke($"{rs.Element} = {(document[rs.Element].Setting < 0 ? "−1" : "+1")}");
            return;
        }
        if (clicks == 2 && CableAt(p) is { } cable)
        {
            if (cable.Wire is { } w)
            {
                Change(() => document.Wires.Remove(w));
                Message?.Invoke($"cable {w.From} → {w.To}.{w.Port} pulled");
            }
            else
            {
                Change(() => document.Scope.Channels[cable.Channel] = null);
                Message?.Invoke($"{cable.Source} off scope channel {PanelPalette.ChannelName(cable.Channel)}");
            }
            return;
        }
        if (layout.SlotAt(p) is { Type: not null } slot)
        {
            if (document.Find(slot.Element) is null)
            {
                Message?.Invoke($"{slot.Element} is not in use: plug a cable into it");
                return;
            }
            Addressed = slot.Element;
            Address?.Invoke(slot.Element);
            Message?.Invoke($"{slot.Element} on the voltmeter");
            InvalidateVisual();
        }
    }

    private void Start(DragMode mode, string? source, Point anchor)
    {
        drag = mode;
        dragSource = source;
        dragAnchor = anchor;
        InvalidateVisual();
    }

    /// <summary>The left button released at a point: a carried cable goes into the jack there, or is left out.</summary>
    public void Up(Point p)
    {
        Update();
        var j = layout.JackAt(p);
        switch (drag)
        {
            case DragMode.FromOutput when dragSource is { } src:
                if (j is { Kind: JackKind.Input or JackKind.InitialCondition })
                    Plug(src, j.Element, j.Port);
                else if (j is { Kind: JackKind.Scope })
                    SetChannel(src, j.Index);
                break;
            case DragMode.ToInput when j is { Kind: JackKind.Output }:
                Plug(j.Element, dragTarget.Element, dragTarget.Port);
                break;
            case DragMode.ToScope when j is { Kind: JackKind.Output }:
                SetChannel(j.Element, dragChannel);
                break;
        }
        drag = DragMode.None;
        dragSource = null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        Down(e.GetPosition(this), e.ClickCount);
        if (drag != DragMode.None)
            CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        Up(e.GetPosition(this));
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        mouse = e.GetPosition(this);
        var j = layout.JackAt(mouse);
        if (j != hoverJack)
        {
            hoverJack = j;
            if (j is not null && drag == DragMode.None)
                Message?.Invoke(JackText(j));
        }
        string? name = null;
        if (drag == DragMode.None)
        {
            name = j switch
            {
                { Kind: JackKind.Output } => j.Element,
                { Kind: JackKind.Input or JackKind.InitialCondition } => document.WireAt(j.Element, j.Port)?.From,
                { Kind: JackKind.Scope } => document.Scope.Channels[j.Index],
                _ => CableAt(mouse)?.Source ?? (layout.SlotAt(mouse) is { Type: not null } s && document.Find(s.Element) is not null ? s.Element : null),
            };
            if (name is not null && document.Find(name) is null)
                name = null;
        }
        if (name != probed)
        {
            probed = name;
            Probe?.Invoke(name);
        }
        Cursor = drag != DragMode.None ? Cursors.Cross : j is not null ? Cursors.Hand : null;
        InvalidateVisual();
    }

    private string JackText(RackJack j) => j.Kind switch
    {
        JackKind.Output => $"{j.Element} output {j.Index + 1} (bused)",
        JackKind.Scope => $"scope channel {PanelPalette.ChannelName(j.Index)}",
        _ => document.WireAt(j.Element, j.Port) is { } w
            ? $"{j.Element}.{j.Port} ← {w.From}{(w.Weight == 10 ? ", weight 10" : "")}"
            : $"{j.Element}.{j.Port} open (0)",
    };

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        hoverJack = null;
        if (probed is not null)
        {
            probed = null;
            Probe?.Invoke(null);
        }
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            return;        // zoom: the window handles it
        if (layout.SlotAt(e.GetPosition(this)) is { Type: { Kind: ElementKind.Potentiometer or ElementKind.Input or ElementKind.Generator } } slot)
        {
            if (document.Find(slot.Element) is { } el && Editor is { } ed)
                ed.Turn(el, Math.Sign(e.Delta), (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            else
                Message?.Invoke($"{slot.Element} is not in use: plug a cable into it first");
            e.Handled = true;
        }
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        ContextMenu? menu = null;
        if (layout.JackAt(p) is { Kind: JackKind.Input or JackKind.InitialCondition } j && document.WireAt(j.Element, j.Port) is { } plugged)
            menu = Editor?.CordMenu(plugged, rack: true);
        else if (CableAt(p) is { } c)
        {
            if (c.Wire is { } w)
                menu = Editor?.CordMenu(w, rack: true);
            else
            {
                menu = new ContextMenu();
                var item = new MenuItem { Header = $"_Pull {c.Source} off scope channel {PanelPalette.ChannelName(c.Channel)}" };
                item.Click += (_, _) => Change(() => document.Scope.Channels[c.Channel] = null);
                menu.Items.Add(item);
            }
        }
        else if (layout.SlotAt(p) is { Type: not null } slot && document.Find(slot.Element) is { } el)
            menu = Editor?.ElementMenu(el, rack: true);
        if (menu is not null)
        {
            menu.PlacementTarget = this;
            menu.IsOpen = true;
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && drag != DragMode.None)
        {
            drag = DragMode.None;
            ReleaseMouseCapture();
            InvalidateVisual();
            e.Handled = true;
        }
    }
}
