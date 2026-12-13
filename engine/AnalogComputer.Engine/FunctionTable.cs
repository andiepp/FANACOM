namespace AnalogComputer.Engine;

/// <summary>
/// A function generator's curve: 1025 points over x = -1 .. +1 machine unit (1024 intervals),
/// interpolated linearly. Inputs outside ±1 use the end points.
/// </summary>
public sealed class FunctionTable
{
    public const int Intervals = 1024;

    public FunctionTable(string name, IReadOnlyList<double> points, Func<double, double>? ideal = null)
    {
        if (points.Count != Intervals + 1)
            throw new PatchException($"a function table has {Intervals + 1} points, not {points.Count}");
        Name = name;
        Points = [.. points];
        Ideal = ideal;
    }

    public string Name { get; }

    /// <summary>f(-1 + 2i/1024), i = 0..1024, in machine units.</summary>
    public double[] Points { get; }

    /// <summary>The exact function, for the reference simulator; null for a drawn curve.</summary>
    public Func<double, double>? Ideal { get; }

    public static FunctionTable From(string name, Func<double, double> f)
    {
        var points = new double[Intervals + 1];
        for (int i = 0; i <= Intervals; i++)
            points[i] = f(-1.0 + 2.0 * i / Intervals);
        return new FunctionTable(name, points, f);
    }

    /// <summary>The table as the engine holds it, in value format and limited to ±1.25 machine units.</summary>
    public long[] Quantize(Formats f) =>
        [.. Points.Select(p => Math.Clamp(f.ToValue(p), -f.Limit, f.Limit))];

    /// <summary>Linear interpolation of the table points, in double (reference simulator, drawn curves).</summary>
    public double Interpolate(double x)
    {
        x = Math.Clamp(x, -1.0, 1.0);
        double u = (x + 1.0) * Intervals / 2.0;
        int i = Math.Min((int)u, Intervals - 1);
        double frac = u - i;
        return Points[i] + (Points[i + 1] - Points[i]) * frac;
    }
}
