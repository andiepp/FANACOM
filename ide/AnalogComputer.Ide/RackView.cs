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

/// <summary>A module placed in the rack and its place on the panel; its plate (the title strip) moves it.</summary>
public sealed record RackBox(RackModule Module, Rect Bounds)
{
    public Rect Plate => new(Bounds.X, Bounds.Y, Bounds.Width, RackLayout.Header);
}

/// <summary>
/// The rack's patch panel (design 6.9): a fixed row with the scope's channel jacks and the analog inputs, then
/// the patch's own rows of modules, 24 units wide, and an empty row below them to place into. Each module has
/// its input jacks and three bused output jacks per element (potentiometers two).
/// </summary>
public sealed class RackLayout
{
    public const double SlotWidth = 44, Pitch = 24, AmpHeight = 248, Header = 24, Pad = 6, Gap = 10, Margin = 16;
    public const double JackRadius = 7.5;

    /// <summary>One rack unit, and the space between two modules.</summary>
    public const double Unit = 48, ModuleGap = 2;

    public const double RowHeight = Header + AmpHeight + Pad;

    public List<RackField> Fields { get; } = [];
    public List<RackSlot> Slots { get; } = [];
    public List<RackJack> Jacks { get; } = [];
    public List<RackBox> Boxes { get; } = [];

    /// <summary>The patch's rows, the empty one below them included.</summary>
    public List<Rect> Rows { get; } = [];
    public Size Size { get; private set; }

    private readonly Dictionary<string, RackSlot> slotOf = [];
    private readonly Dictionary<(string, string), RackJack> inputOf = [];
    private readonly Dictionary<string, List<RackJack>> outputsOf = [];

    public static int Outputs(ElementKind kind) => kind == ElementKind.Potentiometer ? 2 : 3;

    private static Color C(string s) => Retro.C(s);

    /// <summary>The colours of the classic fields, by kind.</summary>
    public static (Color Top, Color Bottom) Colors(ElementKind? kind) => kind switch
    {
        ElementKind.Integrator => (C("#4A6886"), C("#33506C")),
        ElementKind.Summer => (C("#5A7444"), C("#425A30")),
        ElementKind.Potentiometer => (C("#7A6544"), C("#5A4A30")),
        ElementKind.Multiplier or ElementKind.Function or ElementKind.Comparator => (C("#6E4F6E"), C("#523A52")),
        ElementKind.Reference or ElementKind.Generator => (C("#55595E"), C("#3A3D41")),
        ElementKind.Input or ElementKind.Accel => (C("#3F6466"), C("#2C4A4C")),
        _ => (C("#3E444B"), C("#262A2F")),
    };

    /// <summary>The top of the patch's first row.</summary>
    public static double RowsTop => Margin + RowHeight + Gap;

    public static Rect RowRect(int row) => new(Margin, RowsTop + row * (RowHeight + Gap), RackSetup.Width * Unit, RowHeight);

    public static Rect ModuleRect(RackModuleType type, int row, int at) =>
        new(Margin + at * Unit, RowsTop + row * (RowHeight + Gap), type.Width * Unit - ModuleGap, RowHeight);

    /// <summary>The row and unit where a module of this width goes when the mouse holds it at a point (its centre).</summary>
    public static (int Row, int At) Snap(Point p, int width)
    {
        int row = (int)Math.Floor((p.Y - RowsTop) / (RowHeight + Gap));
        int at = (int)Math.Round((p.X - Margin) / Unit - width / 2.0);
        return (row, Math.Clamp(at, 0, RackSetup.Width - width));
    }

    public static RackLayout Build(PanelDocument doc)
    {
        var l = new RackLayout();
        var cap = doc.Capacity;
        // the fixed row: the scope's four channel jacks and the analog inputs
        double x = Margin;
        void Field(string title, ElementType? type, int count)
        {
            var (top, bottom) = Colors(type?.Kind);
            var r = new Rect(x, Margin, count * SlotWidth + 2 * Pad, RowHeight);
            l.Fields.Add(new RackField(title, r, top, bottom));
            for (int i = 0; i < count; i++)
            {
                string name = type is { } t ? t.NameOf(i) : PanelPalette.ChannelName(i);
                var slot = new RackSlot(type is null ? "" : name, type, new Rect(r.X + Pad + i * SlotWidth, r.Y + Header, SlotWidth, AmpHeight));
                l.Slots.Add(slot);
                if (type is null)
                    l.Add(new RackJack("", name, JackKind.Scope, new Point(slot.Bounds.X + SlotWidth / 2, slot.Bounds.Y + 74), i));
                else
                    l.AddJacks(slot, type);
            }
            x = r.Right + Gap;
        }
        Field("SCOPE", null, 4);
        Field("ANALOG INPUTS", ElementType.Input, cap.Inputs);
        // the board's own periphery (design 6.11): switches, buttons, RGB LEDs; the MAX1000's button and LEDs
        {
            var parts = Enumerable.Range(0, cap.Switches).Select(i => (Name: $"SW{i}", Type: ElementType.Switch))
                .Concat(Enumerable.Range(0, cap.Buttons).Select(i => (Name: $"BTN{i}", Type: ElementType.Button)))
                .Concat(Enumerable.Range(0, cap.Leds).Select(i => (Name: $"LD{ElementType.Led.FirstNumber + i}", Type: ElementType.Led)))
                .Concat(Enumerable.Range(0, cap.Lamps).Select(i => (Name: $"LED{i}", Type: ElementType.Lamp))).ToList();
            if (parts.Count > 0)       // not on a machine without a periphery
            {
                var r = new Rect(x, Margin, parts.Count * SlotWidth + 2 * Pad, RowHeight);
                l.Fields.Add(new RackField(BoardSupport.BoardName(doc.Profile), r, C("#2F5D45"), C("#1F4230")));
                for (int i = 0; i < parts.Count; i++)
                {
                    var slot = new RackSlot(parts[i].Name, parts[i].Type, new Rect(r.X + Pad + i * SlotWidth, r.Y + Header, SlotWidth, AmpHeight));
                    l.Slots.Add(slot);
                    l.AddJacks(slot, parts[i].Type);
                }
                x = r.Right + Gap;
            }
        }
        // the MAX1000's accelerometer, an axis each
        if (cap.Accels > 0)
            Field("ACCELEROMETER", ElementType.Accel, cap.Accels);
        // the patch's rows
        var rack = doc.Rack ?? new RackSetup();
        int rows = rack.Rows + 1;
        for (int r = 0; r < rows; r++)
            l.Rows.Add(RowRect(r));
        foreach (var m in rack.Modules)
        {
            var type = m.Kind;
            var etype = ElementType.Of(type.Kind);
            var r = ModuleRect(type, m.Row, m.At);
            var (top, bottom) = Colors(type.Kind);
            l.Fields.Add(new RackField(type.Plate, r, top, bottom));
            l.Boxes.Add(new RackBox(m, r));
            double tier = AmpHeight / type.Tiers;
            double x0 = r.X + (r.Width - type.Columns * SlotWidth) / 2;
            for (int i = 0; i < m.Elements.Count; i++)
            {
                var slot = new RackSlot(m.Elements[i], etype,
                    new Rect(x0 + i % type.Columns * SlotWidth, r.Y + Header + i / type.Columns * tier, SlotWidth, tier));   // row by row: P1 P2 / P3 P4
                l.Slots.Add(slot);
                l.AddJacks(slot, etype);
            }
        }
        l.Size = new Size(2 * Margin + RackSetup.Width * Unit, RowRect(rows - 1).Bottom + Margin);
        return l;
    }

    public RackBox? BoxAt(Point p) => Boxes.FirstOrDefault(b => b.Bounds.Contains(p));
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
            // half a unit's height: the input left, the two bused outputs right of it
            Add(new RackJack(slot.Element, "in", JackKind.Input, new Point(b.X + 12, b.Y + 101), 0));
            for (int k = 0; k < 2; k++)
                Add(new RackJack(slot.Element, "out", JackKind.Output, new Point(b.X + 32, b.Y + 90 + k * 22), k));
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
        if (type.HasOutput)
            for (int k = 0; k < 3; k++)
                Add(new RackJack(slot.Element, "out", JackKind.Output, new Point(xout, b.Y + 186 + k * Pitch), k));
    }

    /// <summary>The lever of a switch or the cap of a button: a click there flips or presses it.</summary>
    public static Rect KeyArea(RackSlot s) => new(s.Bounds.X + 6, s.Bounds.Y + 40, SlotWidth - 12, 70);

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

    public static Point DialOf(RackSlot s) => new(s.Bounds.X + SlotWidth / 2, s.Bounds.Y + 36);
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

    private enum DragMode { None, FromOutput, ToInput, ToScope, Module }
    private DragMode drag;
    private string? dragSource;
    private (string Element, string Port) dragTarget;
    private int dragChannel;
    private Point dragAnchor;
    private Point mouse;
    private RackJack? hoverJack;
    private string? probed;
    private RackModuleType? placing;
    private string? pressedKey;

    /// <summary>A switch or button is on: the machine's value (the board's pins), else its setting.</summary>
    private bool KeyOn(string name, PanelElement? el) =>
        el is not null && (Editor?.ValueOf(name) is { } v ? v > 0.5 : el.Setting > 0);
    private RackModule? moving;
    private Vector grab;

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
            RackPlan.Complete(value);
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

    /// <summary>A module picked in the library: the next click on a row places it (Shift keeps placing, Esc stops).</summary>
    public RackModuleType? Placing
    {
        get => placing;
        set
        {
            placing = value;
            if (value is not null)
                Focus();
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
            if (slot.Type is not { } t || t.Kind is ElementKind.Potentiometer or ElementKind.Reference or ElementKind.Input or ElementKind.Accel || BoardSupport.IsBoard(t.Kind) || document.Find(slot.Element) is null)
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
        RackModuleType? ghost = placing ?? (drag == DragMode.Module ? moving?.Kind : null);
        if (ghost is not null && IsMouseOver)
        {
            var (row, at) = drag == DragMode.Module && moving is { } m ? MovedTo(m, mouse) : RackLayout.Snap(mouse, ghost.Width);
            bool fits = row >= 0 && row <= (document.Rack?.Rows ?? 0) && (document.Rack ?? new RackSetup()).Fits(ghost.Width, row, at, moving);
            if (row >= 0)
            {
                var r = RackLayout.ModuleRect(ghost, row, at);
                var c = fits ? Retro.C("#7CFC9A") : Retro.C("#FF6B5B");
                dc.DrawRoundedRectangle(Retro.Solid(Retro.Alpha(c, 0.18)), Retro.Pen(c, 2), r, 6, 6);
                var label = Retro.Text(ghost.Title, 13, c, Dip);
                dc.DrawText(label, new Point(r.X + (r.Width - label.Width) / 2, r.Y + 4));
            }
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
            // the rails of the patch's rows, with a hole per unit; the empty row below says what it is for
            foreach (var row in layout.Rows)
            {
                Retro.Recess(dc, row, Retro.C("#15171A"), 4);
                foreach (double ry in new[] { row.Y + 6, row.Bottom - 6 })
                    for (int u = 0; u < RackSetup.Width; u++)
                        dc.DrawEllipse(Retro.Solid(Retro.C("#0B0C0E")), Retro.Pen(Retro.Alpha(Colors.White, 0.06), 0.8),
                            new Point(row.X + (u + 0.5) * RackLayout.Unit, ry), 2.2, 2.2);
            }
            if (layout.Rows.Count > 0)
            {
                var last = layout.Rows[^1];
                var hint = Retro.Text(document.Rack is { Modules.Count: > 0 } ? "room for more modules: pick one in the library on the left" : "an empty rack: pick modules in the library on the left",
                    13, Retro.Alpha(Cream, 0.35), dip);
                dc.DrawText(hint, new Point(last.X + (last.Width - hint.Width) / 2, last.Y + (last.Height - hint.Height) / 2));
            }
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
        Center(BoardSupport.Label(slot.Element, document.Profile), 12.5, el is null ? Retro.Alpha(Cream, 0.55) : Cream, b.Y + 3);
        var kind = slot.Type.Kind;
        if (kind is not (ElementKind.Potentiometer or ElementKind.Reference or ElementKind.Input or ElementKind.Accel) && !BoardSupport.IsBoard(kind) && el is null)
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
            case ElementKind.Switch:
            {
                // a toggle: up on (+1), down off (its off value)
                var area = RackLayout.KeyArea(slot);
                bool on = KeyOn(slot.Element, el);
                Center("+1", 10, Cream, area.Y - 2);
                Center(el is { OffValue: < 0 } ? "−1" : "0", 10, Cream, area.Bottom - 12);
                var c = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
                dc.DrawRoundedRectangle(Retro.Solid(Retro.C("#15171A")), null, new Rect(c.X - 8, c.Y - 14, 16, 28), 3, 3);
                dc.DrawEllipse(Retro.Metal, Retro.Pen(Retro.Alpha(Colors.Black, 0.6), 0.8), c, 6, 6);
                var tip = new Point(c.X, c.Y + (on ? -15 : 15));
                dc.DrawLine(Retro.Pen(Retro.C("#C9CDD2"), 4.5), c, tip);
                dc.DrawEllipse(Retro.Metal, null, tip, 3.4, 3.4);
                Center(on ? "ON" : "OFF", 9, Retro.Alpha(Cream, el is null ? 0.45 : 0.8), b.Y + 128);
                break;
            }
            case ElementKind.Button:
            {
                // a round cap, lit and sunk while pressed
                var area = RackLayout.KeyArea(slot);
                bool on = KeyOn(slot.Element, el);
                var c = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
                dc.DrawEllipse(Retro.Solid(Retro.C("#121416")), Retro.Pen(Retro.Alpha(Colors.White, 0.12), 1), c, 14, 14);
                dc.DrawEllipse(Retro.Solid(on ? Retro.C("#E8B04A") : Retro.C("#6B7077")), Retro.Pen(Retro.Alpha(Colors.Black, 0.6), 1), c, on ? 10 : 11, on ? 10 : 11);
                if (!on)
                    dc.DrawEllipse(Retro.Solid(Retro.Alpha(Colors.White, 0.18)), null, new Point(c.X - 3, c.Y - 3), 4, 4);
                Center(on ? "+1" : el is { OffValue: < 0 } ? "−1" : "0", 10, Cream, area.Bottom - 10);
                break;
            }
            case ElementKind.Led:
            {
                // the colours of the inputs, mixed in a lens
                foreach (var (colour, k) in BoardSupport.Colours.Select((c, k) => (c, k)))
                {
                    var t = Retro.Text(colour, 9, Retro.Alpha(Cream, 0.7), dip);
                    dc.DrawText(t, new Point(b.X + 4, b.Y + 50 + k * RackLayout.Pitch - t.Height / 2));
                }
                double Level(string colour) => document.WireAt(slot.Element, colour) is { } w && Editor?.ValueOf(w.From) is { } v ? Math.Clamp(v, 0, 1) : 0;
                double cr = Level("r"), cg = Level("g"), cb = Level("b"), peak = Math.Max(cr, Math.Max(cg, cb));
                var c = new Point(b.X + b.Width / 2, b.Y + 160);
                dc.DrawEllipse(Retro.Solid(Retro.C("#2A2C30")), Retro.Pen(Retro.Alpha(Colors.White, 0.15), 1), c, 12, 12);
                if (peak > 0.004)
                {
                    var glow = Color.FromArgb((byte)(255 * Math.Min(1, 0.35 + peak)), (byte)(255 * cr / peak), (byte)(255 * cg / peak), (byte)(255 * cb / peak));
                    dc.DrawEllipse(new RadialGradientBrush(glow, Color.FromArgb(0, glow.R, glow.G, glow.B)), null, c, 12 + 8 * peak, 12 + 8 * peak);
                }
                break;
            }
            case ElementKind.Lamp:
            {
                // one colour: a lens that glows with its input
                double v = document.WireAt(slot.Element, "in") is { } w && Editor?.ValueOf(w.From) is { } x ? Math.Clamp(x, 0, 1) : 0;
                var c = new Point(b.X + b.Width / 2, b.Y + 160);
                dc.DrawEllipse(Retro.Solid(Retro.C("#2A2C30")), Retro.Pen(Retro.Alpha(Colors.White, 0.15), 1), c, 12, 12);
                if (v > 0.004)
                {
                    var glow = Color.FromArgb((byte)(255 * Math.Min(1, 0.35 + v)), 120, 190, 255);
                    dc.DrawEllipse(new RadialGradientBrush(glow, Color.FromArgb(0, glow.R, glow.G, glow.B)), null, c, 12 + 8 * v, 12 + 8 * v);
                }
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
            case ElementKind.Accel:
            {
                // the reading on the board (else the SIM value) and the chip's full scale
                double v = el is null ? 0 : snapshot is { } sn && sn.Has(el.Name) ? sn.Value(el.Name) : el.Setting;
                var win = new Rect(b.X + 3, b.Y + 50, b.Width - 6, 18);
                Retro.Recess(dc, win, Retro.C("#101214"), 2);
                Center(v.ToString("+0.00;−0.00;0.00", CultureInfo.InvariantCulture), 11, Retro.C("#F3F0E6"), win.Y + 2, Retro.Mono);
                Center($"±{document.Run.AccelFullScale} g", 9, Retro.Alpha(Cream, 0.6), b.Y + 76);
                break;
            }
            case ElementKind.Potentiometer:
            {
                // a ten-turn dial and its counter
                double a = el?.Setting ?? 0;
                Retro.Knob(dc, RackLayout.DialOf(slot), 12, a * 3600 % 360);
                var win = new Rect(b.X + 3, b.Y + 51, b.Width - 6, 16);
                Retro.Recess(dc, win, Retro.C("#101214"), 2);
                // a named parameter's counter shows its value (design 6.10)
                string counter = el is null ? "-----" : Parameter.Counter(el);
                Center(counter, counter.Length > 5 ? 9.5 : 11, Retro.C("#F3F0E6"), win.Y + (counter.Length > 5 ? 2.5 : 1.5), Retro.Mono);
                if (el?.Label is { } label && !string.IsNullOrWhiteSpace(label))
                    Center(label.Length > 8 ? label[..8] : label, 9, Retro.Alpha(Cream, 0.75), b.Y + 67);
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
        if (placing is { } type)
        {
            PlaceAt(type, p);
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0)
                Placing = null;
            return;
        }
        if (layout.Boxes.FirstOrDefault(b => b.Plate.Contains(p)) is { } box)
        {
            moving = box.Module;
            grab = p - box.Bounds.TopLeft;
            Start(DragMode.Module, null, p);
            return;
        }        if (layout.JackAt(p) is { } j)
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
        // the board's switches and buttons (design 6.11): one not in use comes onto the patch first
        if (layout.SlotAt(p) is { Type: { Kind: ElementKind.Switch or ElementKind.Button } } ks && RackLayout.KeyArea(ks).Contains(p) && Editor is { } ed)
        {
            if (ed.BoardKeys)
            {
                Message?.Invoke($"{ks.Element} is the board's own: {(ks.Type.Kind == ElementKind.Switch ? "move" : "press")} it on the board");
                return;
            }
            if (document.Find(ks.Element) is null && ks.Type.Kind == ElementKind.Switch)
            {
                // a switch not in use comes onto the patch switched on: one step
                Change(() => Ensure(ks.Element).Setting = 1);
                Message?.Invoke($"{ks.Element} on: +1");
                return;
            }
            if (document.Find(ks.Element) is null)
                Change(() => Ensure(ks.Element));
            var key = document[ks.Element];
            if (key.Kind == ElementKind.Switch)
                ed.Toggle(key);
            else
            {
                ed.Press(key, true);
                pressedKey = key.Name;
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

    private (int Row, int At) MovedTo(RackModule m, Point p)
    {
        var centre = p - grab + new Vector(m.Kind.Width * RackLayout.Unit / 2, RackLayout.RowHeight / 2);
        return RackLayout.Snap(centre, m.Kind.Width);
    }

    private void PlaceAt(RackModuleType type, Point p)
    {
        var (row, at) = RackLayout.Snap(p, type.Width);
        PlaceModule(type.Id, row, at);
    }

    /// <summary>Places a module from the library at a row and unit (the mouse, or the self-test); null if it does not fit.</summary>
    public RackModule? PlaceModule(string typeId, int row, int at)
    {
        var type = RackModuleType.Get(typeId);
        if (row < 0 || document.Rack is { } r && !r.Fits(type.Width, row, at) || row > (document.Rack?.Rows ?? 0))
        {
            Message?.Invoke("no room for the module there: place it on a free part of a row");
            return null;
        }
        if (RackPlan.Left(document, type) <= 0)
        {
            Message?.Invoke($"every {ElementType.Of(type.Kind).Title.ToLowerInvariant()} of the machine is already on the rack");
            return null;
        }
        RackModule? placed = null;
        Change(() => placed = RackPlan.Place(document, typeId, row, at));
        Message?.Invoke($"{type.Title}: {string.Join(", ", placed!.Elements)}");
        return placed;
    }

    /// <summary>Removes a module; one whose elements are in use goes with them and their cables (asked first, unless told).</summary>
    public bool RemoveModule(RackModule m, bool ask = true)
    {
        var used = m.Elements.Where(n => document.Find(n) is not null).ToList();
        if (used.Count > 0 && ask && MessageBox.Show(Window.GetWindow(this)!,
                $"{string.Join(", ", used)} {(used.Count == 1 ? "is" : "are")} in use. Remove the module with {(used.Count == 1 ? "it" : "them")} and {(used.Count == 1 ? "its" : "their")} cables?",
                "Remove module", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return false;
        Change(() => RackPlan.Remove(document, m));
        Message?.Invoke($"{m.Kind.Title} removed{(used.Count > 0 ? $", with {string.Join(", ", used)}" : "")}");
        return true;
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
            case DragMode.Module when moving is { } m:
            {
                var (row, at) = MovedTo(m, p);
                if (row == m.Row && at == m.At)
                    break;
                if (document.Rack is { } rack && rack.Fits(m.Kind.Width, row, at, m))
                {
                    Change(() => RackPlan.Move(document, m, row, at));
                    Message?.Invoke($"{m.Kind.Title} moved");
                }
                else
                {
                    Message?.Invoke("no room for the module there");
                }
                break;
            }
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
        if (pressedKey is not null && document.Find(pressedKey) is { } released && Editor is { } edr)
            edr.Press(released, false);
        pressedKey = null;
        drag = DragMode.None;
        dragSource = null;
        moving = null;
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
        var plate = drag == DragMode.None && placing is null ? layout.Boxes.FirstOrDefault(b => b.Plate.Contains(mouse)) : null;
        if (plate is not null && j is null && hoverPlate != plate.Module)
            Message?.Invoke($"{plate.Module.Kind.Title} ({string.Join(", ", plate.Module.Elements)}): drag its plate to move it, right click to remove it");
        hoverPlate = plate?.Module;
        Cursor = drag == DragMode.Module || plate is not null ? Cursors.SizeAll : placing is not null || drag != DragMode.None ? Cursors.Cross : j is not null ? Cursors.Hand : null;
        InvalidateVisual();
    }

    private RackModule? hoverPlate;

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
        if (layout.SlotAt(e.GetPosition(this)) is { Type: { Kind: ElementKind.Potentiometer or ElementKind.Input or ElementKind.Accel or ElementKind.Generator } } slot)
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
        else
        {
            // an element in use: its menu; a module's plate or an element not in use: the module's menu
            var box = layout.BoxAt(p);
            var el = layout.SlotAt(p) is { Type: not null } slot ? document.Find(slot.Element) : null;
            if (el is not null && !(box?.Plate.Contains(p) ?? false))
                menu = Editor?.ElementMenu(el, rack: true);
            else if (box is not null)
            {
                menu = new ContextMenu();
                var item = new MenuItem { Header = $"_Remove module {box.Module.Kind.Title.ToLowerInvariant()} ({string.Join(", ", box.Module.Elements)})" };
                item.Click += (_, _) => RemoveModule(box.Module);
                menu.Items.Add(item);
            }
        }
        if (menu is not null)
        {
            menu.PlacementTarget = this;
            menu.IsOpen = true;
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && placing is not null)
        {
            Placing = null;
            Message?.Invoke("placing stopped");
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && drag != DragMode.None)
        {
            drag = DragMode.None;
            moving = null;
            ReleaseMouseCapture();
            InvalidateVisual();
            e.Handled = true;
        }
    }
}
