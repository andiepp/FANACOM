using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AnalogComputer.Engine;
using AnalogComputer.Panel;

namespace AnalogComputer.Ide;

/// <summary>
/// The patch panel (design 6.1): classic symbols on a grid, cords from outputs to input jacks,
/// potentiometers turned with the mouse wheel. Every change goes to the machine at once.
/// </summary>
public sealed class PanelView : FrameworkElement
{
    public const double GridStep = 10;

    private PanelDocument document = new();
    private Snapshot? snapshot;
    private PanelPalette palette = PanelPalette.Light;

    private enum DragKind { None, Move, Cord, ReverseCord, Segment }
    private DragKind drag;
    private string? dragElement;
    private Vector dragOffset;
    private bool dragMoved;
    private string? cordFrom;                          // dragging a cord from this output
    private (string Element, string Port)? cordTo;     // dragging a cord from this input
    private Point mouse;
    private bool mouseInside;
    private DateTime lastWheel;
    private string? lastWheelElement;

    // moving a segment of a cord
    private Wire? segWire;
    private List<Point>? segPoints;
    private int segIndex;
    private bool segHorizontal;
    private double segOrigin;
    private Point dragStart;

    private static readonly Brush InBrush = PanelPalette.Frozen("#7B3FE4");
    private static readonly Brush OutBrush = PanelPalette.Frozen("#009C9C");

    public PanelView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Effect = palette.Shadows ? Lift : null;
    }

    public PanelDocument Document
    {
        get => document;
        set
        {
            document = value;
            Selected = null;
            SelectedWire = null;
            InvalidateMeasure();
            InvalidateVisual();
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

    public PanelPalette Palette
    {
        get => palette;
        set
        {
            palette = value;
            Effect = value.Shadows ? Lift : null;
            InvalidateVisual();
        }
    }

    /// <summary>The soft shadow under symbols and cords (instrument look).</summary>
    private static readonly System.Windows.Media.Effects.DropShadowEffect Lift = MakeLift();

    private static System.Windows.Media.Effects.DropShadowEffect MakeLift()
    {
        var e = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Retro.C("#0B1A2A"), Direction = 300, ShadowDepth = 3.5, BlurRadius = 6, Opacity = 0.3,
        };
        e.Freeze();
        return e;
    }

    /// <summary>The element whose value the mouse points at (output, symbol or cord), for the voltmeter; null when none.</summary>
    public event Action<string?>? Probe;
    private string? probed;

    private void SetProbe(string? name)
    {
        if (name == probed)
            return;
        probed = name;
        Probe?.Invoke(name);
    }

    public bool ShowPeaks { get; set; }

    /// <summary>The scaling help's choice: the element to rescale, the cords into it (× c) and from it (× 1/c).</summary>
    public string? HighlightElement { get; private set; }
    private HashSet<Wire> highlightIn = [];
    private HashSet<Wire> highlightOut = [];

    public void Highlight(string? element, IEnumerable<Wire> inputs, IEnumerable<Wire> outputs)
    {
        HighlightElement = element;
        highlightIn = [.. inputs];
        highlightOut = [.. outputs];
        InvalidateVisual();
    }

    public string? Selected { get; private set; }
    public Wire? SelectedWire { get; private set; }

    /// <summary>An element type chosen in the palette: the next click places it.</summary>
    public ElementType? Placing { get; set; }

    /// <summary>Called for a newly placed element before the change is reported (to preset it).</summary>
    public Action<PanelElement>? Placed { get; set; }

    /// <summary>The canvas above the panel for in-place text editing (same coordinates).</summary>
    public Canvas? Overlay { get; set; }

    /// <summary>Raised before the document changes (for undo).</summary>
    public event Action? Changing;

    /// <summary>Raised after the document changed.</summary>
    public event Action? Changed;

    /// <summary>A short message for the status bar.</summary>
    public event Action<string>? Message;

    /// <summary>The selection changed (element, cord or nothing).</summary>
    public event Action? SelectionChanged;

    private void Change(Action apply)
    {
        Changing?.Invoke();
        apply();
        Changed?.Invoke();
        InvalidateMeasure();
        InvalidateVisual();
    }

    private static double Snap(double v) => Math.Round(v / GridStep) * GridStep;

    /// <summary>The area the patch takes on the panel (for zoom to fit).</summary>
    public Rect Extent()
    {
        if (document.Elements.Count == 0)
            return new Rect(0, 0, 100, 100);
        var r = Rect.Empty;
        foreach (var e in document.Elements)
            r.Union(Footprint(e));
        return new Rect(0, 0, r.Right + 60, r.Bottom + 60);
    }

    // ---- layout -------------------------------------------------------------------------------

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = 1400, h = 900;
        foreach (var e in document.Elements)
        {
            var b = SymbolShape.Bounds(e);
            w = Math.Max(w, b.Right + 300);
            h = Math.Max(h, b.Bottom + 200);
        }
        return new Size(w, h);
    }

    // ---- drawing ------------------------------------------------------------------------------

    protected override void OnRender(DrawingContext dc)
    {
        var painter = new SymbolPainter(palette, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        // the paper and its grid are drawn by the PaperView below, so the symbols' shadow falls on it
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));

        var channelOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int ch = 3; ch >= 0; ch--)
            if (document.Scope.Channels[ch] is { } n)
                channelOf[n] = ch;

        // cords below the symbols
        for (int i = 0; i < document.Wires.Count; i++)
        {
            var w = document.Wires[i];
            if (Route(w, i) is not { } route)
                continue;
            bool selected = w == SelectedWire;
            bool hin = highlightIn.Contains(w), hout = highlightOut.Contains(w);
            var brush = selected ? palette.Selection : hin ? InBrush : hout ? OutBrush
                : channelOf.TryGetValue(w.From, out int ch) ? PanelPalette.Channels[ch] : palette.Wire;
            double width = selected || hin || hout ? 2.8 : channelOf.ContainsKey(w.From) ? 2.0 : 1.4;
            DrawPolyline(dc, SymbolPainter.Make(brush, width), route);
        }

        foreach (var e in document.Elements)
        {
            var weights = document.Wires.Where(w => w.To == e.Name).ToDictionary(w => w.Port, w => w.Weight);
            var sources = BoardSupport.IsLight(e.Kind) ? document.Wires.Where(w => w.To == e.Name).ToDictionary(w => w.Port, w => w.From) : null;
            painter.Draw(dc, e, weights, e.Name == Selected, document.Run.TimeScale, n => ValueOf(n), sources);
            DrawState(dc, painter, e, channelOf);
            if (e.Name == HighlightElement)
            {
                var hb = SymbolShape.Bounds(e);
                hb.Inflate(6, 6);
                dc.DrawRoundedRectangle(null, new Pen(OutBrush, 1.4) { DashStyle = DashStyles.Dash }, hb, 4, 4);
            }
        }

        DrawDragging(dc, painter);
        if (Placing is { } t && mouseInside)
        {
            var size = SymbolShape.Of(t.Kind).Size;
            var ghost = new PanelElement { Name = "?", Kind = t.Kind, X = Snap(mouse.X - size.Width / 2), Y = Snap(mouse.Y - size.Height / 2), Setting = t.Kind == ElementKind.Reference ? 1 : t.Kind == ElementKind.Generator ? 0.8 : 0.5, Frequency = 1 };
            dc.PushOpacity(0.45);
            painter.Draw(dc, ghost, new Dictionary<string, int>(), false);
            dc.Pop();
        }
        DrawTip(dc, painter);
    }

    private static void DrawPolyline(DrawingContext dc, Pen pen, IReadOnlyList<Point> pts)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(pts[0], false, false);
            c.PolyLineTo([.. pts.Skip(1)], true, true);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }

    /// <summary>Overload lamp, scope channel tag, peak value.</summary>
    private void DrawState(DrawingContext dc, SymbolPainter painter, PanelElement e, Dictionary<string, int> channelOf)
    {
        var s = snapshot;
        bool overloaded = s is not null && s.Overloaded(e.Name);
        if (overloaded && e.Kind is not (ElementKind.Reference or ElementKind.Input or ElementKind.Accel))
            Retro.Lamp(dc, SymbolShape.Map(e, SymbolPainter.LampOf(e.Kind)), 5, Retro.LampRed, true);
        if (channelOf.TryGetValue(e.Name, out int ch))
        {
            var o = SymbolShape.OutputOf(e);
            var r = SymbolShape.OutputSide(e) switch
            {
                Entry.Left => new Rect(o.X - 9, o.Y - 19, 13, 13),
                Entry.Top => new Rect(o.X + 6, o.Y - 14, 13, 13),
                Entry.Bottom => new Rect(o.X + 6, o.Y + 1, 13, 13),
                _ => new Rect(o.X - 4, o.Y - 19, 13, 13),
            };
            dc.DrawRoundedRectangle(PanelPalette.Channels[ch], null, r, 2, 2);
            painter.DrawText(dc, PanelPalette.ChannelName(ch), 9.5, Brushes.White, new Point(r.X + 6.5, r.Y - 0.5), 0.5, isBold: true);
        }
        if (ShowPeaks && s is not null && s.Has(e.Name) && e.Kind is not (ElementKind.Reference or ElementKind.Input or ElementKind.Accel))
        {
            double pk = s.PeakOf(e.Name);
            var brush = overloaded ? palette.Error : pk > 0.9 ? palette.Warning : palette.Faint;
            var b = SymbolShape.Bounds(e);
            double y = e.Kind is ElementKind.Potentiometer or ElementKind.Function ? b.Bottom + 13 : b.Bottom + 1;
            painter.DrawText(dc, string.Create(CultureInfo.InvariantCulture, $"peak {pk:0.000}"), 9.5, brush, new Point(b.X + 14, y), isMono: true);
        }
    }

    private void DrawDragging(DrawingContext dc, SymbolPainter painter)
    {
        if (drag == DragKind.Cord && cordFrom is not null && document.Find(cordFrom) is { } from)
            DrawPolyline(dc, SymbolPainter.Make(palette.Selection, 2), [SymbolShape.OutputOf(from), mouse]);
        else if (drag == DragKind.ReverseCord && cordTo is { } to && document.Find(to.Element) is { } target)
            DrawPolyline(dc, SymbolPainter.Make(palette.Selection, 2), [mouse, SymbolShape.InputOf(target, to.Port).At]);
    }

    /// <summary>The DVM (design 6.4): the value of the output or cord under the mouse.</summary>
    private void DrawTip(DrawingContext dc, SymbolPainter painter)
    {
        if (!mouseInside || drag != DragKind.None || Placing is not null)
            return;
        string? name = HitOutput(mouse) ?? HitElement(mouse)?.Name ?? HitWire(mouse)?.From;
        if (name is null || document.Find(name) is not { } e)
            return;
        string text = ValueOf(name) is { } v
            ? $"{name} = {v.ToString("+0.0000;−0.0000;0.0000", CultureInfo.InvariantCulture)}"
            : $"{name}";
        if (e.Kind == ElementKind.Potentiometer)
            text += $"   a = {e.Setting.ToString("0.000000", CultureInfo.InvariantCulture)}";
        if (Parameter.Describe(e) is { } parameter)
            text += $"   ({parameter})";
        if (e.Kind == ElementKind.Generator)
            text += $"   {e.Waveform.ToString().ToLowerInvariant()} {SymbolPainter.Hz(e.Frequency)}";
        var t = painter.Text(text, 11.5, palette.TipInk, isMono: true);
        var r = new Rect(mouse.X + 14, mouse.Y + 16, t.Width + 12, t.Height + 6);
        dc.DrawRoundedRectangle(palette.Tip, SymbolPainter.Make(palette.Faint, 0.8), r, 3, 3);
        dc.DrawText(t, new Point(r.X + 6, r.Y + 3));
    }

    /// <summary>The value at an element's output: from the machine, or for a potentiometer folded into a coefficient, computed.</summary>
    public double? ValueOf(string name, int depth = 0)
    {
        var s = snapshot;
        if (s is null || depth > 64 || document.Find(name) is not { } e)
            return null;
        if (s.Has(name))
            return s.Value(name);
        if (e.Kind == ElementKind.Potentiometer)
        {
            var w = document.WireAt(name, "in");
            if (w is null)
                return 0;
            return ValueOf(w.From, depth + 1) is { } v ? v * e.Setting : null;
        }
        return null;
    }

    // ---- cord routing -------------------------------------------------------------------------

    /// <summary>
    /// The cord's path at right angles: the user's corners if segments were moved; otherwise across when
    /// it runs forward and under both symbols when it feeds back; for turned symbols the shortest path.
    /// </summary>
    public List<Point>? Route(Wire w, int index)
    {
        if (document.Find(w.From) is not { } from || document.Find(w.To) is not { } to)
            return null;
        var o = SymbolShape.OutputOf(from);
        var outSide = SymbolShape.OutputSide(from);
        var (i, entry) = SymbolShape.InputOf(to, w.Port);
        if (w.Route is { Count: > 0 } bends)
            return Manual(o, outSide, bends, i, entry);
        if (outSide != Entry.Right || entry == Entry.Right)
            return Generic(o, outSide, i, entry);
        var approach = entry switch
        {
            Entry.Top => new Point(i.X, i.Y - 12),
            Entry.Bottom => new Point(i.X, i.Y + 12),
            _ => i,
        };
        var pts = new List<Point> { o };
        if (approach.X >= o.X + 20)
        {
            double xm = Snap((o.X + approach.X) / 2) + (index % 3 - 1) * 4;
            xm = Math.Clamp(xm, o.X + 8, approach.X - (entry == Entry.Left ? 8 : 0));
            pts.Add(new Point(xm, o.Y));
            pts.Add(new Point(xm, approach.Y));
        }
        else
        {
            double lane = (index % 4) * 5;
            double right = o.X + 10 + lane;
            double left = (entry == Entry.Left ? approach.X - 12 : approach.X) - lane;
            // a cord that feeds back runs below every symbol in its way, as in the classic drawings
            double below = Math.Max(Footprint(from).Bottom, Footprint(to).Bottom) + 10 + lane;
            for (int pass = 0; pass < 12; pass++)
            {
                double y = below;
                foreach (var e in document.Elements)
                {
                    var b = Footprint(e);
                    if (b.Left < right && b.Right > left && b.Top < y && b.Bottom + 10 > y && b.Bottom > Math.Min(o.Y, approach.Y))
                        y = b.Bottom + 10 + lane;
                }
                if (y == below)
                    break;
                below = y;
            }
            pts.Add(new Point(right, o.Y));
            pts.Add(new Point(right, below));
            if (entry == Entry.Left)
            {
                pts.Add(new Point(left, below));
                pts.Add(new Point(left, approach.Y));
            }
            else
            {
                pts.Add(new Point(approach.X, below));
            }
        }
        pts.Add(approach);
        if (approach != i)
            pts.Add(i);
        return Simplify(pts);
    }

    /// <summary>A cord from or to a turned symbol: out of the output, one or two corners, into the jack.</summary>
    private static List<Point> Generic(Point o, Entry outSide, Point i, Entry entry)
    {
        var e = o + SymbolShape.Outward(outSide) * 12;
        var a = entry == Entry.Left && outSide == Entry.Right ? i : i + SymbolShape.Outward(entry) * 12;
        bool outH = outSide is Entry.Left or Entry.Right, inH = entry is Entry.Left or Entry.Right;
        var pts = new List<Point> { o, e };
        if (outH && inH)
        {
            double xm = Snap((e.X + a.X) / 2);
            pts.Add(new Point(xm, e.Y));
            pts.Add(new Point(xm, a.Y));
        }
        else if (!outH && !inH)
        {
            double ym = Snap((e.Y + a.Y) / 2);
            pts.Add(new Point(e.X, ym));
            pts.Add(new Point(a.X, ym));
        }
        else if (outH)
        {
            pts.Add(new Point(a.X, e.Y));
        }
        else
        {
            pts.Add(new Point(e.X, a.Y));
        }
        pts.Add(a);
        pts.Add(i);
        return Simplify(pts);
    }

    /// <summary>A cord through the user's corners; where a symbol has moved since, a corner keeps it at right angles.</summary>
    private static List<Point> Manual(Point o, Entry outSide, IReadOnlyList<Bend> bends, Point i, Entry entry)
    {
        var pts = new List<Point> { o };
        void Join(Point next, bool horizontalFirst)
        {
            var last = pts[^1];
            if (Math.Abs(last.X - next.X) > 0.01 && Math.Abs(last.Y - next.Y) > 0.01)
                pts.Add(horizontalFirst ? new Point(next.X, last.Y) : new Point(last.X, next.Y));
            pts.Add(next);
        }
        bool LastVertical() => pts.Count >= 2 && Math.Abs(pts[^1].X - pts[^2].X) < 0.01 && Math.Abs(pts[^1].Y - pts[^2].Y) > 0.01;
        for (int k = 0; k < bends.Count; k++)
            Join(new Point(bends[k].X, bends[k].Y), k == 0 ? outSide is Entry.Left or Entry.Right : LastVertical());
        Join(i, entry is Entry.Top or Entry.Bottom);
        return Simplify(pts);
    }

    /// <summary>Without repeated points and without corners on a straight line, so segments alternate.</summary>
    private static List<Point> Simplify(List<Point> pts)
    {
        static bool Same(Point a, Point b) => Math.Abs(a.X - b.X) < 0.01 && Math.Abs(a.Y - b.Y) < 0.01;
        var r = new List<Point>();
        foreach (var p in pts)
            if (r.Count == 0 || !Same(r[^1], p))
                r.Add(p);
        for (int k = r.Count - 2; k >= 1; k--)
        {
            var a = r[k - 1];
            var b = r[k];
            var c = r[k + 1];
            bool straight = (Math.Abs(a.X - b.X) < 0.01 && Math.Abs(b.X - c.X) < 0.01) || (Math.Abs(a.Y - b.Y) < 0.01 && Math.Abs(b.Y - c.Y) < 0.01);
            if (straight)
                r.RemoveAt(k);
        }
        return r;
    }

    /// <summary>The area a symbol takes, with its name above and its label or peak below.</summary>
    private Rect Footprint(PanelElement e)
    {
        var b = SymbolShape.Bounds(e);
        double extra = e.Kind is ElementKind.Potentiometer or ElementKind.Function ? 14 : 0;
        if (ShowPeaks)
            extra += 12;
        return new Rect(b.X - 4, b.Y - 16, b.Width + 8, b.Height + 16 + extra);
    }

    // ---- hit testing --------------------------------------------------------------------------

    private string? HitOutput(Point p) =>
        document.Elements.LastOrDefault(e => e.Type.HasOutput && (SymbolShape.OutputOf(e) - p).Length <= 7)?.Name;

    private (string Element, string Port)? HitInput(Point p)
    {
        foreach (var e in Enumerable.Reverse(document.Elements))
            foreach (var port in e.Type.Ports)
                if ((SymbolShape.InputOf(e, port.Name).At - p).Length <= 7)
                    return (e.Name, port.Name);
        return null;
    }

    private PanelElement? HitElement(Point p) =>
        document.Elements.LastOrDefault(e =>
        {
            var b = SymbolShape.Bounds(e);
            b.Inflate(2, 2);
            return b.Contains(p);
        });

    private Wire? HitWire(Point p) => HitSegment(p)?.Wire;

    /// <summary>The cord under the mouse, its path and the segment hit (between points k and k + 1).</summary>
    private (Wire Wire, List<Point> Path, int Segment)? HitSegment(Point p)
    {
        for (int i = document.Wires.Count - 1; i >= 0; i--)
        {
            if (Route(document.Wires[i], i) is not { } r)
                continue;
            for (int k = 1; k < r.Count; k++)
                if (Distance(p, r[k - 1], r[k]) <= 4)
                    return (document.Wires[i], r, k - 1);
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

    // ---- mouse --------------------------------------------------------------------------------

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        mouseInside = true;
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        mouseInside = false;
        SetProbe(null);
        InvalidateVisual();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var p = e.GetPosition(this);
        mouse = p;

        if (Placing is { } type)
        {
            PlaceAt(type, p);
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0)
                Placing = null;
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2 && HitElement(p) is { } dbl)
        {
            Edit(dbl);
            e.Handled = true;
            return;
        }

        if (HitOutput(p) is { } output)
        {
            drag = DragKind.Cord;
            cordFrom = output;
            CaptureMouse();
        }
        else if (HitInput(p) is { } input)
        {
            if (document.WireAt(input.Element, input.Port) is { } plugged)
            {
                // pull the cord out of the jack and carry it to another one
                Change(() => document.Wires.Remove(plugged));
                drag = DragKind.Cord;
                cordFrom = plugged.From;
            }
            else
            {
                drag = DragKind.ReverseCord;
                cordTo = input;
            }
            CaptureMouse();
        }
        else if (HitElement(p) is { } element)
        {
            if (element.Kind == ElementKind.Button)
                Press(element, true);     // pressed while the mouse holds it
            Select(element.Name, null);
            drag = DragKind.Move;
            dragElement = element.Name;
            dragOffset = p - new Point(element.X, element.Y);
            dragMoved = false;
            CaptureMouse();
        }
        else if (HitSegment(p) is { } seg)
        {
            // a click selects the cord; a drag moves the segment under the mouse sideways
            Select(null, seg.Wire);
            drag = DragKind.Segment;
            segWire = seg.Wire;
            segPoints = seg.Path;
            segIndex = seg.Segment;
            dragStart = p;
            dragMoved = false;
            CaptureMouse();
        }
        else
        {
            Select(null, null);
        }
        InvalidateVisual();
        e.Handled = true;
    }

    private static double Snap5(double v) => Math.Round(v / 5) * 5;

    private void MoveSegment()
    {
        if (segWire is null || segPoints is null)
            return;
        if (!dragMoved)
        {
            if ((mouse - dragStart).Length < 3)
                return;
            var a = segPoints[segIndex];
            var b = segPoints[segIndex + 1];
            if (Math.Abs(a.X - b.X) < 0.01 && Math.Abs(a.Y - b.Y) < 0.01)
                return;
            segHorizontal = Math.Abs(a.Y - b.Y) < 0.01;
            // the segments at the jacks stay put: a new short segment takes up the move
            if (segIndex == 0)
            {
                segPoints.Insert(1, segPoints[0]);
                segIndex = 1;
            }
            if (segIndex + 1 == segPoints.Count - 1)
                segPoints.Insert(segPoints.Count - 1, segPoints[^1]);
            segOrigin = segHorizontal ? segPoints[segIndex].Y : segPoints[segIndex].X;
            Changing?.Invoke();
            dragMoved = true;
        }
        double v = Snap5(segOrigin + (segHorizontal ? mouse.Y - dragStart.Y : mouse.X - dragStart.X));
        for (int k = segIndex; k <= segIndex + 1; k++)
            segPoints[k] = segHorizontal ? new Point(segPoints[k].X, v) : new Point(v, segPoints[k].Y);
        segWire.Route = [.. segPoints.Skip(1).Take(segPoints.Count - 2).Select(q => new Bend(q.X, q.Y))];
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        mouse = e.GetPosition(this);
        mouseInside = true;
        if (drag == DragKind.Move && dragElement is not null && document.Find(dragElement) is { } el)
        {
            double x = Math.Max(0, Snap(mouse.X - dragOffset.X)), y = Math.Max(20, Snap(mouse.Y - dragOffset.Y));
            if (x != el.X || y != el.Y)
            {
                if (!dragMoved)
                    Changing?.Invoke();
                dragMoved = true;
                el.X = x;
                el.Y = y;
                InvalidateMeasure();
            }
        }
        else if (drag == DragKind.Segment)
        {
            MoveSegment();
        }
        Cursor = drag == DragKind.Segment ? (dragMoved ? (segHorizontal ? Cursors.SizeNS : Cursors.SizeWE) : Cursors.Arrow)
            : drag != DragKind.None ? (drag == DragKind.Move ? Cursors.SizeAll : Cursors.Cross)
            : Placing is not null ? Cursors.Cross
            : HitOutput(mouse) is not null || HitInput(mouse) is not null ? Cursors.Hand
            : HitElement(mouse) is null && HitSegment(mouse) is { } hs ? SegmentCursor(hs.Path, hs.Segment)
            : null;
        if (drag == DragKind.None)
            SetProbe(HitOutput(mouse) ?? HitElement(mouse)?.Name ?? HitWire(mouse)?.From);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        switch (drag)
        {
            case DragKind.Cord when cordFrom is not null:
                if (HitInput(p) is { } input)
                    Plug(cordFrom, input.Element, input.Port);
                break;
            case DragKind.ReverseCord when cordTo is { } to:
                if (HitOutput(p) is { } output)
                    Plug(output, to.Element, to.Port);
                break;
            case DragKind.Move when dragMoved:
                Changed?.Invoke();
                break;
            case DragKind.Move when dragElement is not null && document.Find(dragElement) is { Kind: ElementKind.Switch } sw:
                Toggle(sw);               // a click on a switch flips it
                break;
            case DragKind.Segment:
                FinishSegment();
                break;
        }
        if (pressed is not null && document.Find(pressed) is { } btn)
            Press(btn, false);
        drag = DragKind.None;
        cordFrom = null;
        cordTo = null;
        dragElement = null;
        segWire = null;
        segPoints = null;
        ReleaseMouseCapture();
        InvalidateVisual();
    }

    private void FinishSegment()
    {
        if (!dragMoved || segWire is null || segPoints is null)
            return;
        var path = Simplify(segPoints);
        segWire.Route = [.. path.Skip(1).Take(path.Count - 2).Select(q => new Bend(q.X, q.Y))];
        Changed?.Invoke();
        Message?.Invoke($"cord {segWire.From} → {segWire.To}.{segWire.Port}: segment moved (right click: automatic route)");
    }

    /// <summary>Drags the cord segment at one point to another, as the mouse would (self-test); false if no cord is there.</summary>
    public bool DragSegment(Point from, Point to)
    {
        if (HitSegment(from) is not { } seg)
            return false;
        segWire = seg.Wire;
        segPoints = seg.Path;
        segIndex = seg.Segment;
        dragStart = from;
        dragMoved = false;
        mouse = to;
        MoveSegment();
        FinishSegment();
        bool moved = dragMoved;
        segWire = null;
        segPoints = null;
        return moved;
    }

    private static Cursor SegmentCursor(List<Point> path, int k) =>
        Math.Abs(path[k].Y - path[k + 1].Y) < 0.01 ? Cursors.SizeNS : Cursors.SizeWE;

    private void Plug(string from, string to, string port)
    {
        var target = document[to];
        var p = target.Type.Ports[target.Type.PortIndex(port)];
        int weight = document.WireAt(to, port)?.Weight ?? 1;
        Change(() => document.Connect(from, to, port, p.Weighted ? weight : 1));
        Message?.Invoke($"cord {from} → {to}.{port}");
    }

    public void PlaceAt(ElementType type, Point p)
    {
        if (document.Free(type) <= 0)
        {
            Message?.Invoke($"all {type.Count(document.Capacity)} of kind {type.Title.ToLowerInvariant()} are in use");
            return;
        }
        var size = SymbolShape.Of(type.Kind).Size;
        // a potentiometer dropped onto a cord goes into it (design 6.1), at 1.000 so nothing changes until it is turned
        var into = type.Kind == ElementKind.Potentiometer ? HitWire(p) : null;
        PanelElement? added = null;
        Change(() =>
        {
            added = document.Add(type, Math.Max(0, Snap(p.X - size.Width / 2)), Math.Max(20, Snap(p.Y - size.Height / 2)));
            Placed?.Invoke(added);
            if (into is not null)
            {
                document.Wires.Remove(into);
                document.Connect(into.From, added.Name, "in");
                document.Connect(added.Name, into.To, into.Port, into.Weight);
                added.Setting = 1;
            }
        });
        Select(added!.Name, null);
        if (into is not null)
            Message?.Invoke($"{added.Name} put into the cord {into.From} → {into.To}.{into.Port}");
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            return;        // zoom: the window handles it
        var p = e.GetPosition(this);
        if (HitElement(p) is { } el && Turn(el, Math.Sign(e.Delta), (Keyboard.Modifiers & ModifierKeys.Shift) != 0))
            e.Handled = true;
    }

    /// <summary>
    /// One notch of the mouse wheel on a potentiometer (±0.01, fine ±0.001), an analog input's SIM value, or a
    /// generator's frequency dial (±1 %, fine ±0.1 %); for both views. One undo step per turn, not per notch.
    /// </summary>
    public bool Turn(PanelElement el, int direction, bool fine)
    {
        if (el.Kind == ElementKind.Generator)
        {
            double factor = fine ? 1.001 : 1.01;
            double hz = Math.Clamp(el.Frequency * (direction > 0 ? factor : 1 / factor), 0.001, Translator.MaxGeneratorFrequency);
            hz = double.Parse(hz.ToString("G6", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            if (lastWheelElement != el.Name || (DateTime.Now - lastWheel).TotalSeconds > 1.5)
                Changing?.Invoke();
            lastWheel = DateTime.Now;
            lastWheelElement = el.Name;
            el.Frequency = hz;
            Changed?.Invoke();
            InvalidateVisual();
            return true;
        }
        if (el.Kind is not (ElementKind.Potentiometer or ElementKind.Input or ElementKind.Accel))
            return false;
        double step = fine ? 0.001 : 0.01;
        double min = el.Kind is ElementKind.Input or ElementKind.Accel ? -1 : Parameter.LowestSetting(el);
        double value = Math.Clamp(Math.Round(el.Setting + direction * step, 6), min, 1);
        if (value != el.Setting)
        {
            if (lastWheelElement != el.Name || (DateTime.Now - lastWheel).TotalSeconds > 1.5)
                Changing?.Invoke();
            lastWheel = DateTime.Now;
            lastWheelElement = el.Name;
            el.Setting = value;
            Changed?.Invoke();
            InvalidateVisual();
        }
        return true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        ContextMenu? menu = null;
        if (HitInput(p) is { } input && document.WireAt(input.Element, input.Port) is { } plugged)
            menu = CordMenu(plugged);
        else if (HitElement(p) is { } el)
        {
            Select(el.Name, null);
            menu = ElementMenu(el);
        }
        else if (HitWire(p) is { } w)
        {
            Select(null, w);
            menu = CordMenu(w);
        }
        if (menu is not null)
        {
            menu.PlacementTarget = this;
            menu.IsOpen = true;
            e.Handled = true;
        }
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            DeleteSelection();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Placing = null;
            if (drag == DragKind.Segment && dragMoved)
                Changed?.Invoke();      // the segment stays where it was dragged to
            segWire = null;
            segPoints = null;
            drag = DragKind.None;
            ReleaseMouseCapture();
            Select(null, null);
            InvalidateVisual();
            e.Handled = true;
        }
        else if (Selected is { } name && document.Find(name) is { } el && e.Key is >= Key.D1 and <= Key.D4 && Keyboard.Modifiers == ModifierKeys.None)
        {
            SetChannel(el.Name, e.Key - Key.D1);
            e.Handled = true;
        }
        else if (Selected is { } rname && document.Find(rname) is { } rel && e.Key == Key.R
                 && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
        {
            Rotate(rel, (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -90 : 90);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    /// <summary>Turns a symbol by 90° steps about its top left corner, which stays on the grid.</summary>
    public void Rotate(PanelElement el, int degrees)
    {
        Change(() => el.Rotation = ((el.Rotation + degrees) % 360 + 360) % 360);
        Message?.Invoke($"{el.Name} turned to {el.Rotation}°");
    }

    public void DeleteSelection()
    {
        if (Selected is { } name)
        {
            Change(() => document.Remove(name));
            Message?.Invoke($"{name} removed");
            Select(null, null);
        }
        else if (SelectedWire is { } w)
        {
            Change(() => document.Wires.Remove(w));
            Message?.Invoke($"cord {w.From} → {w.To}.{w.Port} removed");
            Select(null, null);
        }
    }

    private void Select(string? element, Wire? wire)
    {
        Selected = element;
        SelectedWire = wire;
        SelectionChanged?.Invoke();
    }

    // ---- menus --------------------------------------------------------------------------------

    /// <summary>The rack's frequency steps for a signal generator (1-2-5, up to the engine's limit).</summary>
    private static readonly double[] FrequencySteps = [1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10_000, 20_000, 50_000];

    /// <summary>A generator's frequency typed as Hz, "1.5k" or "2 kHz", clamped to 0 … the engine's limit.</summary>
    private void SetFrequency(PanelElement el, string typed)
    {
        string text = typed.Trim().Replace(',', '.');
        double scale = 1;
        if (text.EndsWith("hz", StringComparison.OrdinalIgnoreCase))
            text = text[..^2].Trim();
        if (text.EndsWith('k') || text.EndsWith('K'))
        {
            scale = 1000;
            text = text[..^1].Trim();
        }
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double hz))
        {
            Message?.Invoke($"not a number: {typed}");
            return;
        }
        hz *= scale;
        if (hz < 0 || hz > Translator.MaxGeneratorFrequency)
            Message?.Invoke($"the generator goes from 0 to {Translator.MaxGeneratorFrequency / 1000:0} kHz");
        Change(() => el.Frequency = Math.Clamp(hz, 0, Translator.MaxGeneratorFrequency));
    }

    /// <summary>A small dialog for a generator's frequency (the rack view, which has no text box on the panel).</summary>
    private void AskFrequency(PanelElement el)
    {
        var box = new TextBox
        {
            Text = el.Frequency.ToString("0.######", CultureInfo.InvariantCulture),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            MinWidth = 160,
            Margin = new Thickness(0, 6, 0, 12),
        };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 72 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 72, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var content = new StackPanel { Margin = new Thickness(14) };
        content.Children.Add(new TextBlock { Text = $"Frequency of {el.Name} in Hz (k for kHz), 0 … {Translator.MaxGeneratorFrequency / 1000:0} kHz" });
        content.Children.Add(box);
        content.Children.Add(buttons);
        var dlg = new Window
        {
            Title = $"{el.Name} frequency",
            Content = content,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Owner = Window.GetWindow(this),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        ok.Click += (_, _) => dlg.DialogResult = true;
        dlg.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        if (dlg.ShowDialog() == true)
            SetFrequency(el, box.Text);
    }

    private static MenuItem Item(string header, Action action, bool isChecked = false, bool enabled = true)
    {
        var m = new MenuItem { Header = header, IsChecked = isChecked, IsEnabled = enabled };
        m.Click += (_, _) => action();
        return m;
    }

    private MenuItem ChannelMenu(string source)
    {
        var m = new MenuItem { Header = "Scope channel" };
        int current = Array.IndexOf(document.Scope.Channels, source);
        for (int ch = 0; ch < 4; ch++)
        {
            int c = ch;
            string other = document.Scope.Channels[ch] is { } o && o != source ? $"  (now {o})" : "";
            m.Items.Add(Item($"_{PanelPalette.ChannelName(ch)}{other}", () => SetChannel(source, c), current == ch));
        }
        m.Items.Add(Item("_Off", () => SetChannel(source, -1), current < 0));
        return m;
    }

    // ---- the board support package (design 6.11) ----------------------------------------------------

    /// <summary>An axis of the accelerometer: the chip's full scale (one for all three axes), its SIM value.</summary>
    public void AccelMenu(ContextMenu menu, PanelElement el, bool rack)
    {
        var f = new MenuItem { Header = "_Full scale" };
        foreach (int g in SerialImage.AccelFullScales)
        {
            int full = g;
            f.Items.Add(Item($"±{g} g", () => Change(() => document.Run.AccelFullScale = full), document.Run.AccelFullScale == g));
        }
        menu.Items.Add(f);
        if (!rack)
            menu.Items.Add(Item("SIM _value…", () => Edit(el)));
    }

    /// <summary>On a board with the package the switches and buttons are the board's own: clicks only say so.</summary>
    public bool BoardKeys { get; set; }

    /// <summary>A button pressed or released: the value changes, the patch does not (no undo step).</summary>
    public event Action? Pushed;

    private string? pressed;

    /// <summary>Flips a switch, one undo step (a click, the rack, the self-test).</summary>
    public void Toggle(PanelElement sw)
    {
        if (BoardKeys)
        {
            Message?.Invoke($"{sw.Name} is the board's switch: move it on the board");
            return;
        }
        Change(() => sw.Setting = sw.Setting > 0 ? 0 : 1);
        Message?.Invoke($"{sw.Name} {(sw.Setting > 0 ? "on: +1" : $"off: {BoardSupport.KeyValue(sw):+0;−0;0}")}");
    }

    /// <summary>Presses or releases a button (the mouse, the rack, the self-test).</summary>
    public void Press(PanelElement button, bool down)
    {
        pressed = down ? button.Name : null;
        if (BoardKeys)
        {
            if (down)
                Message?.Invoke($"{button.Name} is the board's button: press it on the board");
            return;
        }
        if ((button.Setting > 0) == down)
            return;
        button.Setting = down ? 1 : 0;
        Pushed?.Invoke();
        InvalidateVisual();
    }

    /// <summary>
    /// Another number for an element whose kind the machine has several of (A0..A8, LED0..LED7, I1..I16 ...):
    /// every name of the kind, the ones other elements have greyed; a long list (summers, potentiometers)
    /// shows only the free ones. None for the references.
    /// </summary>
    private MenuItem? NumberMenu(PanelElement el)
    {
        var names = document.NamesFor(el).ToList();
        if (names.Count < 2)
            return null;
        var m = new MenuItem { Header = el.Kind == ElementKind.Accel ? "A_xis" : "_Number" };
        bool all = names.Count <= 16;
        foreach (var (name, taken) in names)
        {
            if (taken && !all)
                continue;
            string to = name;
            m.Items.Add(Item(taken ? $"{name}  (in use)" : name, () => Renumber(el, to), name == el.Name, !taken));
        }
        return m;
    }

    /// <summary>Gives an element another free number, one undo step; it stays selected.</summary>
    public void Renumber(PanelElement el, string name)
    {
        if (name == el.Name)
            return;
        string old = el.Name;
        bool selected = Selected == old;
        Change(() => document.Rename(old, name));
        if (selected)
            Select(name, null);
        Message?.Invoke($"{old} is now {name}");
    }

    public void SetChannel(string source, int channel)
    {
        if (document.Find(source) is { } s && !s.Type.HasOutput)
        {
            Message?.Invoke($"{source} is an LED: it has no output for the scope");
            return;
        }
        Change(() =>
        {
            var chs = document.Scope.Channels;
            for (int i = 0; i < 4; i++)
                if (chs[i] == source)
                    chs[i] = null;
            if (channel >= 0)
                chs[channel] = source;
        });
        Message?.Invoke(channel >= 0 ? $"{source} on channel {PanelPalette.ChannelName(channel)}" : $"{source} off the scope");
    }

    /// <summary>An element's menu; on the rack without what only the symbol has (typing in place, turning it).</summary>
    public ContextMenu ElementMenu(PanelElement el, bool rack = false)
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = $"{el.Name}  {el.Type.Title}", IsEnabled = false, FontWeight = FontWeights.SemiBold });
        menu.Items.Add(new Separator());
        if (el.Type.HasOutput)
            menu.Items.Add(ChannelMenu(el.Name));
        if (NumberMenu(el) is { } number)
            menu.Items.Add(number);
        switch (el.Kind)
        {
            case ElementKind.Switch or ElementKind.Button:
            {
                var off = new MenuItem { Header = "_Off value" };
                off.Items.Add(Item("0 (a step)", () => Change(() => el.OffValue = 0), el.OffValue >= 0));
                off.Items.Add(Item("−1 (a control)", () => Change(() => el.OffValue = -1), el.OffValue < 0));
                menu.Items.Add(off);
                if (el.Kind == ElementKind.Switch)
                    menu.Items.Add(Item(el.Setting > 0 ? "Switch o_ff" : "Switch o_n", () => Toggle(el)));
                break;
            }
            case ElementKind.Integrator:
            {
                var k = new MenuItem { Header = "Time scale k0" };
                foreach (int k0 in new[] { 1, 10, 100, 1000 })
                    k.Items.Add(Item($"k0 = {k0}", () => Change(() => el.TimeScale = k0), el.TimeScale == k0));
                menu.Items.Add(k);
                break;
            }
            case ElementKind.Function:
            {
                var f = new MenuItem { Header = "Function" };
                foreach (var t in Functions.All)
                {
                    string name = t.Name;
                    f.Items.Add(Item(name.Replace("_", "__"), () => Change(() => el.Function = name), el.Function == name));
                }
                menu.Items.Add(f);
                break;
            }
            case ElementKind.Potentiometer:
                if (!rack)
                    menu.Items.Add(Item("Set _value…", () => Edit(el)));
                menu.Items.Add(Item("_Parameter…", () => AskParameter(el)));
                break;
            case ElementKind.Reference:
                menu.Items.Add(Item("+1", () => Change(() => el.Setting = 1), el.Setting > 0));
                menu.Items.Add(Item("−1", () => Change(() => el.Setting = -1), el.Setting < 0));
                break;
            case ElementKind.Input when !rack:
                menu.Items.Add(Item("SIM _value…", () => Edit(el)));
                break;
            case ElementKind.Accel:
                AccelMenu(menu, el, rack);
                break;
            case ElementKind.Generator:
            {
                var w = new MenuItem { Header = "_Waveform" };
                foreach (var wave in Enum.GetValues<Waveform>())
                    w.Items.Add(Item(wave.ToString(), () => Change(() => el.Waveform = wave), el.Waveform == wave));
                menu.Items.Add(w);
                if (!rack)
                {
                    menu.Items.Add(Item("_Frequency…", () => Edit(el)));
                    menu.Items.Add(Item("_Amplitude…", () => Edit(el, amplitude: true)));
                }
                else
                {
                    // the rack has no text box on the panel: frequency steps, or a small dialog
                    var f = new MenuItem { Header = "_Frequency" };
                    foreach (double hz in FrequencySteps.Where(x => x <= Translator.MaxGeneratorFrequency))
                        f.Items.Add(Item(hz >= 1000 ? $"{hz / 1000:0} kHz" : $"{hz:0} Hz", () => Change(() => el.Frequency = hz), Math.Abs(el.Frequency - hz) < 1e-9));
                    f.Items.Add(new Separator());
                    f.Items.Add(Item("_Other…", () => AskFrequency(el)));
                    menu.Items.Add(f);
                    var a = new MenuItem { Header = "_Amplitude" };
                    foreach (double amp in new[] { 0.1, 0.2, 0.5, 0.8, 1.0 })
                        a.Items.Add(Item(amp.ToString("0.0", CultureInfo.InvariantCulture), () => Change(() => el.Setting = amp), Math.Abs(el.Setting - amp) < 1e-9));
                    menu.Items.Add(a);
                }
                break;
            }
        }
        menu.Items.Add(new Separator());
        if (!rack)
        {
            var right = Item("Rotate _right", () => Rotate(el, 90));
            right.InputGestureText = "R";
            var left = Item("Rotate _left", () => Rotate(el, -90));
            left.InputGestureText = "Shift+R";
            menu.Items.Add(right);
            menu.Items.Add(left);
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(Item("_Delete", () =>
        {
            Change(() => document.Remove(el.Name));
            Select(null, null);
        }));
        return menu;
    }

    public ContextMenu CordMenu(Wire w, bool rack = false)
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = $"cord {w.From} → {w.To}.{w.Port}", IsEnabled = false, FontWeight = FontWeights.SemiBold });
        menu.Items.Add(new Separator());
        var target = document.Find(w.To);
        bool weighted = target is not null && target.Type.Ports[target.Type.PortIndex(w.Port)].Weighted;
        menu.Items.Add(Item("Weight _1", () => Change(() => document.Connect(w.From, w.To, w.Port, 1)), w.Weight == 1, weighted));
        menu.Items.Add(Item("Weight 1_0", () => Change(() => document.Connect(w.From, w.To, w.Port, 10)), w.Weight == 10, weighted));
        menu.Items.Add(ChannelMenu(w.From));
        if (!rack)
            menu.Items.Add(Item("_Automatic route", () => Change(() => w.Route = null), enabled: w.Route is { Count: > 0 }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("_Remove cord", () =>
        {
            Change(() => document.Wires.Remove(w));
            Select(null, null);
        }));
        return menu;
    }

    // ---- editing values in place ----------------------------------------------------------------

    /// <summary>Potentiometer → Parameter…: name, unit and range in a dialog (design 6.10).</summary>
    public void AskParameter(PanelElement el)
    {
        var dlg = new ParameterDialog(el) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
            SetParameter(el, dlg.ParameterName, dlg.ParameterUnit, dlg.ParameterMinimum, dlg.ParameterMaximum);
    }

    /// <summary>Gives a potentiometer a name, unit and range, one undo step (the dialog, the self-test).</summary>
    public void SetParameter(PanelElement el, string? name, string? unit, double? minimum, double? maximum)
    {
        Change(() => Parameter.Set(el, name, unit, minimum, maximum));
        Message?.Invoke(Parameter.HasRange(el) ? $"{el.Name}: {Parameter.Describe(el)}, a = value / {Parameter.Number(el.Maximum!.Value)}"
            : $"{el.Name}: no range, the dial shows a");
    }

    /// <summary>Sets a potentiometer from a value in its parameter's units (a without a range), one undo step.</summary>
    public void SetValue(PanelElement el, double value)
    {
        var (setting, clamped) = Parameter.SettingFor(el, value);
        if (clamped)
            Message?.Invoke(Parameter.HasRange(el)
                ? $"{el.Label ?? el.Name} goes from {Parameter.RangeText(el)}"
                : "a potentiometer goes from 0 to 1; use weight 10 or an inverter");
        Change(() => el.Setting = setting);
    }

    public void Edit(PanelElement el, bool label = false, bool amplitude = false)
    {
        if (el.Kind == ElementKind.Reference)
        {
            Change(() => el.Setting = el.Setting < 0 ? 1 : -1);
            return;
        }
        if (Overlay is null || el.Kind is not (ElementKind.Potentiometer or ElementKind.Input or ElementKind.Accel or ElementKind.Generator))
            return;
        bool frequency = el.Kind == ElementKind.Generator && !amplitude;
        var box = new TextBox
        {
            Text = label ? el.Label ?? ""
                : frequency ? el.Frequency.ToString("0.######", CultureInfo.InvariantCulture)
                : Parameter.HasRange(el) ? Parameter.Number(Parameter.Value(el))
                : el.Setting.ToString("0.######", CultureInfo.InvariantCulture),
            ToolTip = frequency ? "frequency in Hz (k for kHz)" : amplitude ? "amplitude 0 … 1"
                : Parameter.HasRange(el) ? $"{el.Label ?? el.Name} in {(string.IsNullOrWhiteSpace(el.Unit) ? "its units" : el.Unit)}, {Parameter.RangeText(el)}" : null,
            Width = label ? 120 : 76,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
        };
        Canvas.SetLeft(box, el.X - (label ? 30 : 8));
        Canvas.SetTop(box, el.Y + (label ? 40 : el.Kind == ElementKind.Generator ? 58 : 10));
        Overlay.Children.Add(box);
        bool done = false;
        void Close(bool apply)
        {
            if (done)
                return;
            done = true;
            Overlay.Children.Remove(box);
            if (!apply)
                return;
            if (label)
            {
                Change(() => el.Label = string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim());
                return;
            }
            string text = box.Text.Trim().Replace(',', '.');
            if (frequency)
                SetFrequency(el, box.Text);
            else if (el.Kind == ElementKind.Potentiometer && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double pv))
                SetValue(el, pv);
            else if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            {
                double min = el.Kind is ElementKind.Input or ElementKind.Accel ? -1 : 0;
                if (v < min || v > 1)
                    Message?.Invoke(el.Kind switch
                    {
                        ElementKind.Input or ElementKind.Accel => "an input is between −1 and +1 machine unit",
                        ElementKind.Generator => "the amplitude goes from 0 to 1 machine unit",
                        _ => "a potentiometer goes from 0 to 1; use weight 10 or an inverter",
                    });
                Change(() => el.Setting = Math.Round(Math.Clamp(v, min, 1), 6));
            }
            else
            {
                Message?.Invoke($"not a number: {box.Text}");
            }
            Focus();
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                Close(true);
            else if (e.Key == Key.Escape)
                Close(false);
        };
        box.LostKeyboardFocus += (_, _) => Close(true);
        box.Loaded += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
    }
}

/// <summary>The paper under the patch panel: its colour and the 40-unit grid (separate, so the symbols' shadow falls on it).</summary>
public sealed class PaperView : FrameworkElement
{
    private PanelPalette palette = PanelPalette.Light;

    public PanelPalette Palette
    {
        get => palette;
        set
        {
            palette = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(palette.Background, null, new Rect(RenderSize));
        var pen = SymbolPainter.Make(palette.Grid, 1);
        for (double x = 0; x < RenderSize.Width; x += 40)
            dc.DrawLine(pen, new Point(x, 0), new Point(x, RenderSize.Height));
        for (double y = 0; y < RenderSize.Height; y += 40)
            dc.DrawLine(pen, new Point(0, y), new Point(RenderSize.Width, y));
    }
}
