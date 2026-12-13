using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AnalogComputer.Panel;

namespace AnalogComputer.Ide;

/// <summary>
/// The scope (design 6.4): four channels, time or XY display, the last runs fading out like a
/// persistent screen. ±1.25 machine units fill the screen; one division is 0.25 MU.
/// </summary>
public sealed class ScopeView : FrameworkElement
{
    private static readonly Brush Screen = Retro.Vertical(Retro.C("#5D6C79"), Retro.C("#45525E"));
    private static readonly Pen GridPen = SymbolPainter.Make(PanelPalette.Frozen("#1E4432"), 1);
    private static readonly Pen AxisPen = SymbolPainter.Make(PanelPalette.Frozen("#2D6448"), 1.2);
    private static readonly Pen RailPen = new(PanelPalette.Frozen("#5B2A2A"), 1) { DashStyle = DashStyles.Dash };
    private static readonly Brush LabelBrush = PanelPalette.Frozen("#7FA897");
    private static readonly Brush TimeBaseBrush = PanelPalette.Frozen("#C8E6D6");
    private static readonly Brush[] Traces =
    [
        PanelPalette.Frozen("#FFD24A"), PanelPalette.Frozen("#4FC3F7"), PanelPalette.Frozen("#FF77C0"), PanelPalette.Frozen("#6EE7A0"),
    ];

    private Snapshot? snapshot;
    private Point? cursor;

    public ScopeView()
    {
        ClipToBounds = true;
        RailPen.Freeze();
    }

    public static Brush TraceBrush(int ch) => Traces[ch];

    public ScopeSettings Settings { get; set; } = new();

    public Snapshot? Snapshot
    {
        get => snapshot;
        set
        {
            snapshot = value;
            InvalidateVisual();
        }
    }

    /// <summary>The newest complete picture: the current sweep, or the last finished one.</summary>
    public Sweep? Newest => snapshot?.Current is { Count: > 1 } c ? c : snapshot?.Finished.FirstOrDefault();

    protected override void OnMouseMove(MouseEventArgs e)
    {
        cursor = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        cursor = null;
        InvalidateVisual();
    }

    /// <summary>The tube's face inside its bezel.</summary>
    private Rect ScreenRect() => new(14, 14, Math.Max(40, RenderSize.Width - 28), Math.Max(40, RenderSize.Height - 28));

    private Rect Plot()
    {
        var s = ScreenRect();
        double w = s.Width, h = s.Height;
        if (Settings.Display == ScopeDisplay.XY)
        {
            double side = Math.Max(10, Math.Min(w - 24, h - 44));
            return new Rect(s.X + (w - side) / 2, s.Y + 24, side, side);
        }
        return new Rect(s.X + 12, s.Y + 24, Math.Max(10, w - 24), Math.Max(10, h - 46));
    }

    private static readonly Brush Bezel = Retro.Vertical(Retro.C("#2A3035"), Retro.C("#0B0C0E"));
    private static readonly Brush Face = MakeFace();
    private static readonly Brush Reflection = MakeReflection();

    private static Brush MakeFace()
    {
        var b = new RadialGradientBrush { Center = new Point(0.5, 0.45), GradientOrigin = new Point(0.5, 0.45), RadiusX = 0.75, RadiusY = 0.8 };
        b.GradientStops.Add(new GradientStop(Retro.C("#123222"), 0));
        b.GradientStops.Add(new GradientStop(Retro.C("#08140E"), 0.65));
        b.GradientStops.Add(new GradientStop(Retro.C("#030605"), 1));
        b.Freeze();
        return b;
    }

    private static Brush MakeReflection()
    {
        var b = new RadialGradientBrush { Center = new Point(0.3, 0.12), GradientOrigin = new Point(0.3, 0.12), RadiusX = 0.55, RadiusY = 0.4 };
        b.GradientStops.Add(new GradientStop(Retro.Alpha(Colors.White, 0.09), 0));
        b.GradientStops.Add(new GradientStop(Retro.Alpha(Colors.White, 0), 1));
        b.Freeze();
        return b;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        // the tube in its bezel: a dark frame, a curved face with a glow in the middle
        dc.DrawRectangle(Screen, null, new Rect(RenderSize));
        var outer = new Rect(4, 4, Math.Max(10, RenderSize.Width - 8), Math.Max(10, RenderSize.Height - 8));
        dc.DrawRoundedRectangle(Bezel, Retro.Pen(Retro.Alpha(Colors.White, 0.12), 1), outer, 22, 22);
        var screen = ScreenRect();
        dc.DrawRoundedRectangle(Face, Retro.Pen(Colors.Black, 2), screen, 16, 16);
        dc.PushClip(new RectangleGeometry(screen, 16, 16));
        var plot = Plot();
        DrawGraticule(dc, plot);

        var s = snapshot;
        var face = new Typeface("Consolas");
        FormattedText Text(string t, Brush b, double size = 11) =>
            new(t, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, b, dip);

        // legend: channel and element
        double lx = screen.X + 12;
        for (int ch = 0; ch < 4; ch++)
        {
            string name = Settings.Channels[ch] ?? "—";
            var t = Text($"{PanelPalette.ChannelName(ch)} {name}", Settings.Channels[ch] is null ? LabelBrush : Traces[ch]);
            dc.DrawText(t, new Point(lx, screen.Y + 6));
            lx += t.Width + 14;
        }

        if (s is null)
        {
            dc.DrawText(Text("no machine yet", LabelBrush), new Point(plot.X + 8, plot.Y + 8));
            dc.DrawRoundedRectangle(Reflection, null, screen, 16, 16);
            dc.Pop();
            return;
        }

        dc.PushClip(new RectangleGeometry(plot));
        var sweeps = s.Finished.Take(5).Reverse().ToList();
        for (int i = 0; i < sweeps.Count; i++)
            DrawSweep(dc, plot, sweeps[i], 0.12 + 0.12 * i, glow: false);   // older runs fainter
        if (s.Current is { Count: > 1 } current)
            DrawSweep(dc, plot, current, 1, glow: true);
        else if (s.Finished.FirstOrDefault() is { } last)
            DrawSweep(dc, plot, last, 1, glow: true);
        dc.Pop();

        // time base and trigger, top right beside the legend
        var newest = Newest;
        double length = s.Current is { Count: > 1 } || newest is null ? s.SweepLength : newest.Length;
        string trig = s.Trigger switch
        {
            TriggerSource.ChannelA => "trig A ↑",
            TriggerSource.Free => "free run",
            _ => "trig run",
        };
        string timeBase = Settings.Display == ScopeDisplay.XY
            ? $"sweep {TimeText(length)} · {trig}"
            : $"{TimeText(length / 10)}/div · {TimeText(length)} · {trig}";
        var tb = Text(timeBase, TimeBaseBrush, 12);
        dc.DrawText(tb, new Point(Math.Max(lx, screen.Right - tb.Width - 12), screen.Y + 5));

        // amplitude scale
        string scale = Settings.Display == ScopeDisplay.XY
            ? $"X: {PanelPalette.ChannelName(Settings.XChannel)}  Y: {PanelPalette.ChannelName(Settings.YChannel)}   0.25 MU/div"
            : "0.25 MU/div";
        dc.DrawText(Text(scale, LabelBrush), new Point(screen.X + 12, screen.Bottom - 19));

        if (cursor is { } c && plot.Contains(c) && newest is { Count: > 1 } sw)
            DrawCursor(dc, plot, sw, c, Text);
        dc.DrawRoundedRectangle(Reflection, null, screen, 16, 16);
        dc.Pop();
    }

    private void DrawGraticule(DrawingContext dc, Rect p)
    {
        for (int i = 0; i <= 10; i++)
        {
            double x = p.X + p.Width * i / 10, y = p.Y + p.Height * i / 10;
            dc.DrawLine(i == 5 ? AxisPen : GridPen, new Point(x, p.Top), new Point(x, p.Bottom));
            dc.DrawLine(i == 5 ? AxisPen : GridPen, new Point(p.Left, y), new Point(p.Right, y));
        }
        // ±1 MU: the overload limit
        double y1 = Y(p, 1), y2 = Y(p, -1);
        dc.DrawLine(RailPen, new Point(p.Left, y1), new Point(p.Right, y1));
        dc.DrawLine(RailPen, new Point(p.Left, y2), new Point(p.Right, y2));
        if (Settings.Display == ScopeDisplay.XY)
        {
            double x1 = X(p, 1), x2 = X(p, -1);
            dc.DrawLine(RailPen, new Point(x1, p.Top), new Point(x1, p.Bottom));
            dc.DrawLine(RailPen, new Point(x2, p.Top), new Point(x2, p.Bottom));
        }
    }

    private static double Y(Rect p, double v) => p.Y + p.Height * (0.5 - v / 2.5);
    private static double X(Rect p, double v) => p.X + p.Width * (0.5 + v / 2.5);

    private void DrawSweep(DrawingContext dc, Rect p, Sweep sw, double opacity, bool glow)
    {
        dc.PushOpacity(opacity);
        if (Settings.Display == ScopeDisplay.XY)
        {
            int cx = Settings.XChannel, cy = Settings.YChannel;
            if (sw.Channels[cx] is not null && sw.Channels[cy] is not null)
                DrawLine(dc, cy, sw.Count, k => new Point(X(p, sw.Samples[cx][k]), Y(p, sw.Samples[cy][k])), glow);
        }
        else
        {
            double length = sw.Length > 0 ? sw.Length : 1;
            for (int ch = 0; ch < 4; ch++)
            {
                if (sw.Channels[ch] is null)
                    continue;
                var data = sw.Samples[ch];
                DrawLine(dc, ch, sw.Count, k => new Point(p.X + p.Width * Math.Min(1, k * sw.Dt / length), Y(p, data[k])), glow);
            }
        }
        dc.Pop();
    }

    private static readonly Pen[] GlowPens = [.. Traces.Select(b => Retro.Pen(Retro.Alpha(((SolidColorBrush)b).Color, 0.22), 5))];
    private static readonly Pen[] BeamPens = [.. Traces.Select(b => Retro.Pen(Retro.Lighten(((SolidColorBrush)b).Color, 0.35), 1.4))];

    /// <summary>A trace as the phosphor shows it: a soft halo in the channel's colour under a bright line.</summary>
    private static void DrawLine(DrawingContext dc, int ch, int count, Func<int, Point> at, bool glow)
    {
        if (count < 2)
            return;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(Safe(at(0)), false, false);
            var pts = new Point[count - 1];
            for (int k = 1; k < count; k++)
                pts[k - 1] = Safe(at(k));
            c.PolyLineTo(pts, true, false);
        }
        g.Freeze();
        if (glow)
            dc.DrawGeometry(null, GlowPens[ch], g);
        dc.DrawGeometry(null, BeamPens[ch], g);
    }

    private static Point Safe(Point p) => new(double.IsFinite(p.X) ? p.X : 0, double.IsFinite(p.Y) ? p.Y : 0);

    private void DrawCursor(DrawingContext dc, Rect p, Sweep sw, Point c, Func<string, Brush, double, FormattedText> text)
    {
        if (Settings.Display == ScopeDisplay.XY)
        {
            double vx = (c.X - p.X) / p.Width * 2.5 - 1.25, vy = (0.5 - (c.Y - p.Y) / p.Height) * 2.5;
            dc.DrawText(text($"x {vx:+0.000;−0.000}  y {vy:+0.000;−0.000}", LabelBrush, 11), new Point(p.Right - 170, p.Bottom - 18));
            return;
        }
        double t = (c.X - p.X) / p.Width * sw.Length;
        int k = (int)Math.Round(t / sw.Dt);
        dc.DrawLine(AxisPen, new Point(c.X, p.Top), new Point(c.X, p.Bottom));
        var lines = new List<(string, Brush)> { ($"t {TimeText(t)}", LabelBrush) };
        for (int ch = 0; ch < 4; ch++)
            if (sw.Channels[ch] is not null && k >= 0 && k < sw.Count)
                lines.Add(($"{PanelPalette.ChannelName(ch)} {sw.Samples[ch][k]:+0.0000;−0.0000}", Traces[ch]));
        double y = p.Y + 6, x = c.X + 8 > p.Right - 110 ? c.X - 110 : c.X + 8;
        foreach (var (s, b) in lines)
        {
            dc.DrawText(text(s, b, 11), new Point(x, y));
            y += 14;
        }
    }

    public static string TimeText(double seconds) => seconds switch
    {
        >= 1 => $"{seconds:0.###} s",
        >= 1e-3 => $"{seconds * 1e3:0.###} ms",
        _ => $"{seconds * 1e6:0.###} µs",
    };
}
