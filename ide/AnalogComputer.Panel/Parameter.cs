using System.Globalization;
using AnalogComputer.Engine;

namespace AnalogComputer.Panel;

/// <summary>
/// A potentiometer as a named parameter (design 6.10, D11): with a range, its setting a covers
/// 0 … maximum at full scale (a = value / maximum); the minimum only limits the dial.
/// </summary>
public static class Parameter
{
    /// <summary>True for a potentiometer with a range: it shows and takes its value in its own units.</summary>
    public static bool HasRange(PanelElement e) => e.Kind == ElementKind.Potentiometer && e.Maximum is > 0;

    /// <summary>The parameter's value: a × maximum, or a for a potentiometer without a range.</summary>
    public static double Value(PanelElement e) => HasRange(e) ? e.Setting * e.Maximum!.Value : e.Setting;

    /// <summary>The lowest setting the dial goes to: minimum / maximum, or 0.</summary>
    public static double LowestSetting(PanelElement e) =>
        HasRange(e) ? Math.Clamp((e.Minimum ?? 0) / e.Maximum!.Value, 0, 1) : 0;

    /// <summary>The setting for a value in the parameter's units, kept inside the range (true if it had to be).</summary>
    public static (double Setting, bool Clamped) SettingFor(PanelElement e, double value)
    {
        double max = HasRange(e) ? e.Maximum!.Value : 1;
        double min = HasRange(e) ? e.Minimum ?? 0 : 0;
        double v = Math.Clamp(value, min, max);
        return (Math.Clamp(Math.Round(v / max, 6), LowestSetting(e), 1), v != value);
    }

    /// <summary>Checks a range: maximum above 0, 0 ≤ minimum &lt; maximum.</summary>
    public static string? Check(double? minimum, double? maximum)
    {
        if (maximum is null)
            return minimum is null ? null : "a minimum needs a maximum";
        if (!double.IsFinite(maximum.Value) || maximum <= 0)
            return "the maximum must be above 0";
        if (minimum is { } min && (!double.IsFinite(min) || min < 0 || min >= maximum))
            return "the minimum must be from 0 up to below the maximum";
        return null;
    }

    /// <summary>Gives a potentiometer a name, unit and range; a stays, raised to the new minimum if below it.</summary>
    public static void Set(PanelElement e, string? name, string? unit, double? minimum, double? maximum)
    {
        if (Check(minimum, maximum) is { } problem)
            throw new PatchException($"{e.Name}: {problem}");
        e.Label = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        e.Unit = maximum is null || string.IsNullOrWhiteSpace(unit) ? null : unit.Trim();
        e.Minimum = maximum is null || minimum is 0 ? null : minimum;
        e.Maximum = maximum;
        e.Setting = Math.Max(e.Setting, LowestSetting(e));
    }

    /// <summary>A value with four significant digits, as dials and lists show it.</summary>
    public static string Number(double v)
    {
        if (v == 0)
            return "0";
        int digits = (int)Math.Floor(Math.Log10(Math.Abs(v))) + 1;
        int decimals = Math.Clamp(4 - digits, 0, 6);
        return Math.Round(v, decimals).ToString("0." + new string('#', decimals), CultureInfo.InvariantCulture);
    }

    /// <summary>The value for a counter window of about six characters ("39.48", "1250", "0.1257").</summary>
    public static string Counter(PanelElement e)
    {
        if (!HasRange(e))
            return e.Setting.ToString("0.000", CultureInfo.InvariantCulture);
        double v = Value(e);
        if (v == 0)
            return "0.000";
        int digits = (int)Math.Floor(Math.Log10(Math.Abs(v))) + 1;
        int decimals = Math.Clamp(4 - digits, 0, 4);
        return v.ToString("0." + new string('0', decimals), CultureInfo.InvariantCulture).TrimEnd('.');
    }

    /// <summary>The value with its unit: "39.48 N/m".</summary>
    public static string WithUnit(PanelElement e) =>
        Number(Value(e)) + (string.IsNullOrWhiteSpace(e.Unit) ? "" : " " + e.Unit);

    /// <summary>The range with its unit: "0 … 100 N/m".</summary>
    public static string RangeText(PanelElement e) =>
        HasRange(e) ? $"{Number(e.Minimum ?? 0)} … {Number(e.Maximum!.Value)}" + (string.IsNullOrWhiteSpace(e.Unit) ? "" : " " + e.Unit) : "0 … 1";

    /// <summary>"k spring = 39.48 N/m (0 … 100 N/m)" for the tooltip and messages; the name alone without a range.</summary>
    public static string? Describe(PanelElement e)
    {
        if (e.Kind != ElementKind.Potentiometer)
            return null;
        string name = string.IsNullOrWhiteSpace(e.Label) ? e.Name : e.Label!;
        return HasRange(e) ? $"{name} = {WithUnit(e)} ({RangeText(e)})" : string.IsNullOrWhiteSpace(e.Label) ? null : e.Label;
    }
}
