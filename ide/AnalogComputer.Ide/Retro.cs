using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace AnalogComputer.Ide;

/// <summary>
/// The instrument kit both views share (design 6.8): raised panels, screws, lamps, banana jacks and plugs,
/// skirted knobs, nixie tubes. Everything is drawn as shaded vector shapes, no bitmaps; an original look
/// after the machines of the 1960s, with no maker's names or marks.
/// </summary>
public static class Retro
{
    public static readonly FontFamily Family = new("Bahnschrift, Segoe UI");
    public static readonly Typeface Label = new(Family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Condensed);
    public static readonly Typeface Light = new(Family, FontStyles.Normal, FontWeights.Light, FontStretches.Condensed);
    public static readonly Typeface Mono = new("Consolas");

    private static readonly Dictionary<(Color, Color), Brush> Verticals = [];
    private static readonly Dictionary<(Color, Color, Color), Brush> Radials = [];
    private static readonly Dictionary<Color, Brush> Glows = [];
    private static readonly Dictionary<(Color, double), Pen> Pens = [];
    private static readonly Dictionary<Color, Brush> Solids = [];

    public static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static Color Darken(Color c, double t) => Mix(c, Color.FromArgb(c.A, 0, 0, 0), t);
    public static Color Lighten(Color c, double t) => Mix(c, Color.FromArgb(c.A, 255, 255, 255), t);
    public static Color Alpha(Color c, double a) => Color.FromArgb((byte)(255 * a), c.R, c.G, c.B);

    public static Brush Solid(Color c)
    {
        if (!Solids.TryGetValue(c, out var b))
        {
            b = new SolidColorBrush(c);
            b.Freeze();
            Solids[c] = b;
        }
        return b;
    }

    /// <summary>A gradient from top to bottom of whatever it fills.</summary>
    public static Brush Vertical(Color top, Color bottom)
    {
        if (!Verticals.TryGetValue((top, bottom), out var b))
        {
            b = new LinearGradientBrush(top, bottom, 90);
            b.Freeze();
            Verticals[(top, bottom)] = b;
        }
        return b;
    }

    /// <summary>A round body lit from the upper left: highlight, colour, shade.</summary>
    public static Brush Radial(Color highlight, Color body, Color shade)
    {
        if (!Radials.TryGetValue((highlight, body, shade), out var b))
        {
            var r = new RadialGradientBrush { GradientOrigin = new Point(0.38, 0.32), Center = new Point(0.45, 0.42), RadiusX = 0.65, RadiusY = 0.65 };
            r.GradientStops.Add(new GradientStop(highlight, 0));
            r.GradientStops.Add(new GradientStop(body, 0.5));
            r.GradientStops.Add(new GradientStop(shade, 1));
            r.Freeze();
            b = r;
            Radials[(highlight, body, shade)] = b;
        }
        return b;
    }

    /// <summary>The halo of a lit lamp or key: the colour fading out.</summary>
    public static Brush Glow(Color c)
    {
        if (!Glows.TryGetValue(c, out var b))
        {
            var r = new RadialGradientBrush();
            r.GradientStops.Add(new GradientStop(Alpha(c, 0.55), 0));
            r.GradientStops.Add(new GradientStop(Alpha(c, 0.22), 0.45));
            r.GradientStops.Add(new GradientStop(Alpha(c, 0), 1));
            r.Freeze();
            b = r;
            Glows[c] = b;
        }
        return b;
    }

    public static Pen Pen(Color c, double width)
    {
        if (!Pens.TryGetValue((c, width), out var p))
        {
            p = new Pen(Solid(c), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            p.Freeze();
            Pens[(c, width)] = p;
        }
        return p;
    }

    public static readonly Brush Metal = Radial(C("#FFFFFF"), C("#B8BCC0"), C("#5A5E62"));
    public static readonly Color LampRed = C("#FF3A1A");
    public static readonly Color LampGreen = C("#2FD36A");
    public static readonly Color Amber = C("#FFB000");

    /// <summary>A raised panel: a soft shadow below, a gradient, a light top edge and a dark bottom edge.</summary>
    public static void Plate(DrawingContext dc, Rect r, Color top, Color bottom, double radius = 4, bool shadow = true)
    {
        if (shadow)
        {
            dc.DrawRoundedRectangle(Solid(Alpha(Colors.Black, 0.18)), null, new Rect(r.X - 1, r.Y + 2, r.Width + 2, r.Height + 4), radius + 2, radius + 2);
            dc.DrawRoundedRectangle(Solid(Alpha(Colors.Black, 0.25)), null, new Rect(r.X, r.Y + 2, r.Width, r.Height + 1.5), radius, radius);
        }
        dc.DrawRoundedRectangle(Vertical(top, bottom), null, r, radius, radius);
        dc.DrawLine(Pen(Alpha(Colors.White, 0.35), 1), new Point(r.X + radius, r.Y + 0.6), new Point(r.Right - radius, r.Y + 0.6));
        dc.DrawLine(Pen(Alpha(Colors.Black, 0.3), 1), new Point(r.X + radius, r.Bottom - 0.6), new Point(r.Right - radius, r.Bottom - 0.6));
    }

    /// <summary>A recessed area (a screen, a window): darker at the top edge, as if lit from above.</summary>
    public static void Recess(DrawingContext dc, Rect r, Color fill, double radius = 3)
    {
        dc.DrawRoundedRectangle(Solid(fill), null, r, radius, radius);
        dc.DrawRoundedRectangle(Vertical(Alpha(Colors.Black, 0.55), Alpha(Colors.Black, 0)), null, new Rect(r.X, r.Y, r.Width, Math.Min(8, r.Height)), radius, radius);
        dc.DrawLine(Pen(Alpha(Colors.White, 0.4), 1), new Point(r.X + radius, r.Bottom + 0.5), new Point(r.Right - radius, r.Bottom + 0.5));
    }

    public static void Screw(DrawingContext dc, Point c, double r = 4.5)
    {
        dc.DrawEllipse(Metal, Pen(Alpha(Colors.Black, 0.45), 0.7), c, r, r);
        dc.DrawLine(Pen(Alpha(Colors.Black, 0.55), 1), new Point(c.X - r * 0.6, c.Y + r * 0.35), new Point(c.X + r * 0.6, c.Y - r * 0.35));
    }

    /// <summary>A signal lamp: glowing in its colour when lit, a dull lens when dark.</summary>
    public static void Lamp(DrawingContext dc, Point c, double r, Color color, bool lit)
    {
        if (lit)
        {
            dc.DrawEllipse(Glow(color), null, c, r * 2.9, r * 2.9);
            dc.DrawEllipse(Radial(Lighten(color, 0.85), color, Darken(color, 0.45)), Pen(Darken(color, 0.5), 0.8), c, r, r);
        }
        else
        {
            var off = Mix(color, C("#3A3A3A"), 0.62);
            dc.DrawEllipse(Radial(Lighten(off, 0.3), off, Darken(off, 0.55)), Pen(Alpha(Colors.Black, 0.5), 0.8), c, r, r);
        }
        dc.DrawEllipse(Solid(Alpha(Colors.White, lit ? 0.55 : 0.28)), null, new Point(c.X - r * 0.32, c.Y - r * 0.38), r * 0.3, r * 0.2);
    }

    /// <summary>A banana jack: a coloured collar (red output, black input, yellow IC), a nickel sleeve, the hole.</summary>
    public static void Jack(DrawingContext dc, Point c, Color collar, double r = 8)
    {
        dc.DrawEllipse(Solid(Alpha(Colors.Black, 0.45)), null, new Point(c.X, c.Y + 1.3), r + 0.8, r + 0.8);
        dc.DrawEllipse(Radial(Lighten(collar, 0.35), collar, Darken(collar, 0.45)), null, c, r, r);
        dc.DrawEllipse(Metal, null, c, r * 0.6, r * 0.6);
        dc.DrawEllipse(Solid(C("#050505")), null, c, r * 0.34, r * 0.34);
    }

    /// <summary>A banana plug seen from above: the cord's colour and the metal of a stacked plug's socket.</summary>
    public static void Plug(DrawingContext dc, Point c, Color body, double r = 9)
    {
        dc.DrawEllipse(Solid(Alpha(Colors.Black, 0.35)), null, new Point(c.X + 2, c.Y + 3), r, r);
        dc.DrawEllipse(Radial(Lighten(body, 0.45), body, Darken(body, 0.5)), Pen(Darken(body, 0.55), 0.8), c, r, r);
        dc.DrawEllipse(Metal, null, c, r * 0.4, r * 0.4);
        dc.DrawEllipse(Solid(C("#111111")), null, c, r * 0.16, r * 0.16);
    }

    /// <summary>A knob with a ribbed metal skirt and a black cap; the pointer at the angle (0 = up, clockwise).</summary>
    public static void Knob(DrawingContext dc, Point c, double r, double angle, bool skirt = true)
    {
        dc.DrawEllipse(Solid(Alpha(Colors.Black, 0.4)), null, new Point(c.X + 0.5, c.Y + 3), r + 0.5, r + 0.5);
        double cap = r;
        if (skirt)
        {
            dc.DrawEllipse(Radial(C("#E4E8EC"), C("#B3BAC1"), C("#7D868F")), Pen(C("#5F6871"), 0.8), c, r, r);
            for (int i = 0; i < 36; i++)
            {
                double a = i * Math.PI / 18;
                dc.DrawLine(Pen(Alpha(C("#4C555E"), 0.55), 0.8),
                    new Point(c.X + Math.Sin(a) * r * 0.8, c.Y - Math.Cos(a) * r * 0.8),
                    new Point(c.X + Math.Sin(a) * r * 0.97, c.Y - Math.Cos(a) * r * 0.97));
            }
            cap = r * 0.7;
        }
        dc.DrawEllipse(Radial(C("#757B84"), C("#2E3238"), C("#16181B")), Pen(C("#0C0D0F"), 0.8), c, cap, cap);
        double t = angle * Math.PI / 180;
        var dir = new Vector(Math.Sin(t), -Math.Cos(t));
        dc.DrawLine(Pen(C("#F4EFE2"), Math.Max(1.6, r * 0.13)), c + dir * cap * 0.2, c + dir * r * 0.9);
    }

    /// <summary>
    /// Nixie tubes: one glass per digit, the unlit digits a faint mesh of eights, the lit digit glowing orange.
    /// A '.' lights the comma of the tube before it.
    /// </summary>
    public static void Nixie(DrawingContext dc, Rect area, string text, int tubes, double pixelsPerDip)
    {
        dc.DrawRoundedRectangle(Vertical(C("#0C0B0A"), C("#211D19")), Pen(C("#000000"), 1), area, 5, 5);
        dc.DrawLine(Pen(Alpha(Colors.White, 0.45), 1), new Point(area.X + 5, area.Bottom + 0.5), new Point(area.Right - 5, area.Bottom + 0.5));
        var cells = new List<(string Ch, bool Dot)>();
        foreach (char ch in text)
        {
            if (ch == '.' && cells.Count > 0)
                cells[^1] = (cells[^1].Ch, true);
            else
                cells.Add((ch.ToString(), false));
        }
        while (cells.Count < tubes)
            cells.Insert(0, (" ", false));
        double gap = 3, pad = 6;
        double w = (area.Width - 2 * pad - (tubes - 1) * gap) / tubes, h = area.Height - 2 * pad;
        for (int i = 0; i < tubes; i++)
        {
            var t = new Rect(area.X + pad + i * (w + gap), area.Y + pad, w, h);
            dc.DrawRoundedRectangle(Vertical(C("#1E1610"), C("#120D0A")), Pen(C("#3A2E24"), 0.8), t, w * 0.45, w * 0.3);
            dc.DrawRectangle(Solid(Alpha(Colors.White, 0.06)), null, new Rect(t.X + w * 0.12, t.Y + 4, w * 0.16, h - 8));
            double size = h * 0.86;
            Digit(dc, "8", t, size, pixelsPerDip, null);
            if (i < cells.Count && cells[i].Ch != " ")
                Digit(dc, cells[i].Ch, t, size, pixelsPerDip, C("#FFB066"));
            if (i < cells.Count && cells[i].Dot)
            {
                var d = new Point(t.Right - w * 0.14, t.Bottom - h * 0.14);
                dc.DrawEllipse(Glow(C("#FF6A00")), null, d, 5, 5);
                dc.DrawEllipse(Solid(C("#FFC080")), null, d, 1.8, 1.8);
            }
        }
    }

    private static void Digit(DrawingContext dc, string s, Rect tube, double size, double pixelsPerDip, Color? lit)
    {
        var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Light, size, Brushes.White, pixelsPerDip);
        var g = ft.BuildGeometry(new Point(tube.X + (tube.Width - ft.Width) / 2, tube.Y + (tube.Height - ft.Height) / 2 + size * 0.02));
        if (lit is not { } c)
        {
            dc.DrawGeometry(null, Pen(Alpha(C("#8A6A50"), 0.22), 0.6), g);
            return;
        }
        dc.DrawGeometry(null, Pen(Alpha(C("#FF4A00"), 0.16), 7), g);
        dc.DrawGeometry(null, Pen(Alpha(C("#FF6A10"), 0.32), 3.6), g);
        dc.DrawGeometry(Solid(c), Pen(C("#FFE2C0"), 0.5), g);
    }

    public static FormattedText Text(string s, double size, Color color, double pixelsPerDip, Typeface? face = null) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face ?? Label, size, Solid(color), pixelsPerDip);
}

/// <summary>A key with a lamp in its cap (design 6.8): light grey when off, lit in its colour and pressed in when on.</summary>
public sealed class BacklitKey : ToggleButton
{
    public static readonly DependencyProperty LightProperty = DependencyProperty.Register(
        nameof(Light), typeof(Color), typeof(BacklitKey), new FrameworkPropertyMetadata(Colors.White, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly ControlTemplate KeyTemplate = MakeTemplate();

    private static ControlTemplate MakeTemplate()
    {
        var t = new ControlTemplate(typeof(BacklitKey));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        cp.SetValue(MarginProperty, new TemplateBindingExtension(PaddingProperty));
        t.VisualTree = cp;
        t.Seal();
        return t;
    }

    public BacklitKey()
    {
        Template = KeyTemplate;
        MinWidth = 52;
        Height = 34;
        Margin = new Thickness(3, 0, 3, 4);
        Padding = new Thickness(8, 0, 8, 2);
        FontFamily = Retro.Family;
        FontWeight = FontWeights.SemiBold;
        FontStretch = FontStretches.Condensed;
        FontSize = 14;
        Cursor = Cursors.Hand;
        Focusable = false;
        Foreground = Retro.Solid(Retro.C("#2C3640"));
    }

    public Color Light
    {
        get => (Color)GetValue(LightProperty);
        set => SetValue(LightProperty, value);
    }

    private void Update()
    {
        bool on = IsChecked == true;
        Padding = on ? new Thickness(8, 4, 8, 0) : new Thickness(8, 0, 8, 2);
        Foreground = Retro.Solid(on ? Retro.C("#1D1608") : Retro.C("#2C3640"));
        InvalidateVisual();
    }

    protected override void OnChecked(RoutedEventArgs e) { base.OnChecked(e); Update(); }
    protected override void OnUnchecked(RoutedEventArgs e) { base.OnUnchecked(e); Update(); }
    protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); InvalidateVisual(); }
    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        bool on = IsChecked == true;
        double w = RenderSize.Width, h = RenderSize.Height - 3;
        double down = on ? 2 : IsPressed ? 1 : 0;
        // the key's side below its cap
        dc.DrawRoundedRectangle(Retro.Solid(Retro.C("#6E7883")), null, new Rect(0, 3, w, h), 5, 5);
        var cap = new Rect(0, down, w, h);
        if (on)
        {
            var halo = cap;
            halo.Inflate(12, 10);
            dc.DrawRoundedRectangle(Retro.Glow(Light), null, halo, 14, 14);
            dc.DrawRoundedRectangle(Retro.Radial(Retro.Lighten(Light, 0.9), Light, Retro.Darken(Light, 0.4)), Retro.Pen(Retro.C("#4E5660"), 1), cap, 5, 5);
        }
        else
        {
            dc.DrawRoundedRectangle(Retro.Vertical(Retro.C("#F8FAFB"), Retro.C("#C6CED6")), Retro.Pen(IsMouseOver ? Retro.C("#2F3A45") : Retro.C("#5D6670"), 1), cap, 5, 5);
            dc.DrawRoundedRectangle(Retro.Vertical(Retro.Alpha(Light, 0), Retro.Alpha(Light, 0.3)), null, new Rect(1, down + h * 0.45, w - 2, h * 0.55 - 1), 4, 4);
        }
        dc.DrawLine(Retro.Pen(Retro.Alpha(Colors.White, on ? 0.6 : 0.9), 1), new Point(5, down + 1.5), new Point(w - 5, down + 1.5));
    }
}

/// <summary>A rotary switch: a skirted knob turned with a click (Shift or right click: back) or the mouse wheel; its setting beside it.</summary>
public sealed class RotarySwitch : FrameworkElement
{
    private int selected = -1;

    public RotarySwitch()
    {
        Focusable = true;
        Cursor = Cursors.Hand;
        FocusVisualStyle = null;
    }

    public List<string> Items { get; } = [];

    public double KnobSize { get; set; } = 40;

    /// <summary>The label width beside the knob (0: as wide as the longest setting).</summary>
    public double LabelWidth { get; set; }

    public event EventHandler? SelectionChanged;

    public int SelectedIndex
    {
        get => selected;
        set
        {
            if (value == selected)
                return;
            selected = value;
            InvalidateVisual();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private double Dip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    private double LabelSpace() =>
        LabelWidth > 0 ? LabelWidth : Items.Select(s => Retro.Text(s, 15, Colors.Black, Dip).Width).DefaultIfEmpty(30).Max() + 4;

    protected override Size MeasureOverride(Size availableSize) => new(KnobSize + 14 + LabelSpace(), KnobSize + 8);

    private void Step(int d)
    {
        if (Items.Count == 0)
            return;
        SelectedIndex = Math.Clamp((selected < 0 ? 0 : selected) + d, 0, Items.Count - 1);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        Step((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
        e.Handled = true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        Step(-1);
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Step(e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Right or Key.Up) { Step(1); e.Handled = true; }
        else if (e.Key is Key.Left or Key.Down) { Step(-1); e.Handled = true; }
    }

    private double AngleOf(int i) => Items.Count <= 1 ? 0 : -135 + 270.0 * i / (Items.Count - 1);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        double r = KnobSize / 2;
        var c = new Point(r + 6, RenderSize.Height / 2);
        for (int i = 0; i < Items.Count; i++)
        {
            double a = AngleOf(i) * Math.PI / 180;
            var dir = new Vector(Math.Sin(a), -Math.Cos(a));
            dc.DrawLine(Retro.Pen(i == selected ? Retro.C("#E06A10") : Retro.C("#3B4651"), i == selected ? 2 : 1.1), c + dir * (r + 1.5), c + dir * (r + 5));
        }
        Retro.Knob(dc, c, r - 1, selected >= 0 ? AngleOf(selected) : 0);
        if (selected >= 0 && selected < Items.Count)
        {
            var t = Retro.Text(Items[selected], 15, Retro.C("#24303B"), Dip);
            dc.DrawText(t, new Point(KnobSize + 14, (RenderSize.Height - t.Height) / 2));
        }
    }
}

/// <summary>A signal lamp as an element of its own (run, overload).</summary>
public sealed class LampView : FrameworkElement
{
    private bool lit;

    public Color Color { get; set; } = Retro.LampRed;
    public double Diameter { get; set; } = 12;

    public bool IsLit
    {
        get => lit;
        set
        {
            if (value == lit)
                return;
            lit = value;
            InvalidateVisual();
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(Diameter + 8, Diameter + 8);

    protected override void OnRender(DrawingContext dc) =>
        Retro.Lamp(dc, new Point(RenderSize.Width / 2, RenderSize.Height / 2), Diameter / 2, Color, lit);
}

/// <summary>The digital voltmeter (design 6.4): the value as nixie tubes, sign and four decimals of a machine unit.</summary>
public sealed class NixieDisplay : FrameworkElement
{
    private string text = "";

    public int Tubes { get; set; } = 6;
    public double TubeWidth { get; set; } = 22;
    public double TubeHeight { get; set; } = 44;

    public string Text
    {
        get => text;
        set
        {
            if (value == text)
                return;
            text = value;
            InvalidateVisual();
        }
    }

    /// <summary>A value as the voltmeter shows it: "+0.4600", or dashes when there is none.</summary>
    public static string Format(double? v) =>
        v is { } x ? Math.Clamp(x, -9.9999, 9.9999).ToString("+0.0000;−0.0000;+0.0000", CultureInfo.InvariantCulture) : "------";

    /// <summary>A named parameter's value on the voltmeter (design 6.10): five digits, the point where it falls ("+39.478", "+100.00").</summary>
    public static string FormatValue(double v)
    {
        double x = Math.Clamp(v, -99999, 99999);
        int digits = x == 0 ? 1 : Math.Max(1, (int)Math.Floor(Math.Log10(Math.Abs(x))) + 1);
        int decimals = Math.Clamp(5 - digits, 0, 4);
        string s = Math.Abs(x).ToString(decimals == 0 ? "0" : "0." + new string('0', decimals), CultureInfo.InvariantCulture);
        if (s.Replace(".", "").Length > 5 && decimals > 0)      // rounding carried a digit: 9.99996 → 10.000
            s = Math.Abs(x).ToString("0." + new string('0', decimals - 1), CultureInfo.InvariantCulture);
        return (x < 0 ? "−" : "+") + s;
    }

    protected override Size MeasureOverride(Size availableSize) => new(Tubes * (TubeWidth + 3) + 9, TubeHeight + 12);

    protected override void OnRender(DrawingContext dc) =>
        Retro.Nixie(dc, new Rect(RenderSize), text, Tubes, VisualTreeHelper.GetDpi(this).PixelsPerDip);
}
