using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AnalogComputer.Ide;

/// <summary>
/// Draws the program's icon with the instrument kit (design 6.8): a small front panel with a CRT showing a
/// damped oscillation, a lit key and two banana jacks. Written as a multi-size .ico (PNG entries) by
/// <c>FANACOM.exe --icon &lt;file.ico&gt;</c>; the result is app.ico in the project.
/// </summary>
public static class IconMaker
{
    public static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];

    public static void Write(string file)
    {
        var pngs = Sizes.Select(s => (Size: s, Data: Png(s))).ToList();
        using var fs = File.Create(file);
        using var w = new BinaryWriter(fs);
        w.Write((ushort)0);
        w.Write((ushort)1);
        w.Write((ushort)pngs.Count);
        int offset = 6 + 16 * pngs.Count;
        foreach (var (size, data) in pngs)
        {
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((ushort)1);
            w.Write((ushort)32);
            w.Write(data.Length);
            w.Write(offset);
            offset += data.Length;
        }
        foreach (var (_, data) in pngs)
            w.Write(data);
    }

    /// <summary>Every size side by side on a light and a dark strip, each pixel shown 1:1 and the small ones also 4Ã—.</summary>
    public static byte[] Preview()
    {
        var v = new DrawingVisual();
        int width = Sizes.Sum() + 10 * Sizes.Length + 10 + 4 * (16 + 24 + 32) + 40;
        using (var dc = v.RenderOpen())
        {
            for (int row = 0; row < 2; row++)
            {
                dc.DrawRectangle(new SolidColorBrush(row == 0 ? Color.FromRgb(240, 240, 240) : Color.FromRgb(32, 32, 32)), null, new Rect(0, row * 276, width, 276));
                double x = 10;
                foreach (int s in Sizes)
                {
                    dc.DrawImage(Decode(Png(s)), new Rect(x, row * 276 + 10, s, s));
                    x += s + 10;
                }
                foreach (int s in new[] { 16, 24, 32 })
                {
                    var group = new DrawingGroup();
                    RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.NearestNeighbor);
                    group.Children.Add(new ImageDrawing(Decode(Png(s)), new Rect(x, row * 276 + 10, s * 4, s * 4)));
                    dc.DrawDrawing(group);
                    x += s * 4 + 10;
                }
            }
        }
        var bmp = new RenderTargetBitmap(width, 552, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static BitmapSource Decode(byte[] png)
    {
        using var ms = new MemoryStream(png);
        var d = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return d.Frames[0];
    }

    public static byte[] Png(int size)
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 256.0, size / 256.0));
            Draw(dc, size);
            dc.Pop();
        }
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>The icon in 256 units; small sizes get bolder lines and fewer details so they stay readable.</summary>
    private static void Draw(DrawingContext dc, int size)
    {
        bool small = size <= 24, tiny = size <= 20;
        double k = 256.0 / size;            // one pixel of the target in drawing units
        // the panel: instrument blue-grey with a light top edge
        var panel = new Rect(4, 4, 248, 248);
        dc.DrawRoundedRectangle(Retro.Vertical(Retro.C("#6C7C8A"), Retro.C("#3B4752")), Retro.Pen(Retro.C("#1E252C"), Math.Max(3, k)), panel, 44, 44);
        if (!small)
            dc.DrawLine(Retro.Pen(Retro.Alpha(Colors.White, 0.35), 3), new Point(46, 8), new Point(210, 8));

        // the CRT: dark bezel, green-black face
        var bezel = small ? new Rect(18, 18, 220, 220) : new Rect(22, 22, 212, 150);
        dc.DrawRoundedRectangle(Retro.Vertical(Retro.C("#2A3035"), Retro.C("#08090A")), null, bezel, small ? 34 : 26, small ? 34 : 26);
        var face = bezel;
        face.Inflate(small ? -14 : -12, small ? -14 : -12);
        var glow = new RadialGradientBrush { Center = new Point(0.5, 0.45), GradientOrigin = new Point(0.5, 0.45), RadiusX = 0.75, RadiusY = 0.8 };
        glow.GradientStops.Add(new GradientStop(Retro.C("#174A30"), 0));
        glow.GradientStops.Add(new GradientStop(Retro.C("#0A1A12"), 0.7));
        glow.GradientStops.Add(new GradientStop(Retro.C("#030605"), 1));
        dc.DrawRoundedRectangle(glow, null, face, small ? 22 : 16, small ? 22 : 16);
        dc.PushClip(new RectangleGeometry(face, small ? 22 : 16, small ? 22 : 16));
        if (!small)
        {
            var grid = Retro.Pen(Retro.Alpha(Retro.C("#5DFF9A"), 0.16), Math.Max(1.5, k * 0.8));
            for (int i = 1; i < 6; i++)
                dc.DrawLine(grid, new Point(face.X + face.Width * i / 6, face.Y), new Point(face.X + face.Width * i / 6, face.Bottom));
            for (int i = 1; i < 4; i++)
                dc.DrawLine(grid, new Point(face.X, face.Y + face.Height * i / 4), new Point(face.Right, face.Y + face.Height * i / 4));
        }
        // the trace: a damped oscillation, amber with a phosphor halo
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            int n = 120;
            double cycles = tiny ? 1.6 : small ? 2 : 2.6, x0 = face.X + 4, w = face.Width - 8, y0 = face.Y + face.Height / 2, a = face.Height * (small ? 0.38 : 0.4);
            for (int i = 0; i <= n; i++)
            {
                double t = (double)i / n;
                var p = new Point(x0 + w * t, y0 - a * Math.Exp(-1.3 * t) * Math.Cos(2 * Math.PI * cycles * t));
                if (i == 0)
                    c.BeginFigure(p, false, false);
                else
                    c.LineTo(p, true, true);
            }
        }
        g.Freeze();
        double line = Math.Max(1.6 * k, 6);
        dc.DrawGeometry(null, Retro.Pen(Retro.Alpha(Retro.C("#FFB000"), small ? 0.22 : 0.28), line * (small ? 2 : 3.2)), g);
        dc.DrawGeometry(null, Retro.Pen(Retro.C("#FFD27A"), line), g);
        dc.DrawGeometry(null, Retro.Pen(Retro.C("#FFF4D8"), line * 0.4), g);
        if (!small)
        {
            var reflection = new RadialGradientBrush { Center = new Point(0.3, 0.1), GradientOrigin = new Point(0.3, 0.1), RadiusX = 0.6, RadiusY = 0.45 };
            reflection.GradientStops.Add(new GradientStop(Retro.Alpha(Colors.White, 0.14), 0));
            reflection.GradientStops.Add(new GradientStop(Retro.Alpha(Colors.White, 0), 1));
            dc.DrawRectangle(reflection, null, face);
        }
        dc.Pop();
        if (small)
            return;

        // the front panel below: a lit OP key and two banana jacks
        var key = new Rect(30, 190, 92, 44);
        dc.DrawRoundedRectangle(Retro.Glow(Retro.C("#3DDC5A")), null, new Rect(key.X - 14, key.Y - 12, key.Width + 28, key.Height + 24), 18, 18);
        dc.DrawRoundedRectangle(Retro.Solid(Retro.C("#2B3138")), null, new Rect(key.X, key.Y + 5, key.Width, key.Height), 9, 9);
        dc.DrawRoundedRectangle(Retro.Radial(Retro.C("#E8FFEE"), Retro.C("#3DDC5A"), Retro.C("#166A2A")), Retro.Pen(Retro.C("#1E3A24"), 2), key, 9, 9);
        Retro.Jack(dc, new Point(162, 212), Retro.C("#C0392B"), 20);
        Retro.Jack(dc, new Point(212, 212), Retro.C("#1A1A1A"), 20);
    }
}
