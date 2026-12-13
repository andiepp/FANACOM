// Phase 1 measurements for decisions D2 (number formats) and D6 (integration method, frame rate).
// Writes design/phase1-results.md (tables only; the report is design/phase1-report.md).
//
//     dotnet run -c Release --project tools/Measure [-- quick]

using System.Diagnostics;
using System.Globalization;
using System.Text;
using AnalogComputer.Engine;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
bool quick = args.Contains("quick");
double longRun = quick ? 10 : 100;

var md = new StringBuilder();
void Line(string s = "")
{
    Console.WriteLine(s);
    md.AppendLine(s);
}

var methods = new[] { Integration.Euler, Integration.SemiImplicit, Integration.Heun };
var frames = new[] { 1e-6, 2e-6 };

Line("# Phase 1 measurements (generated)");
Line();
Line($"Generated {DateTime.Now:yyyy-MM-dd HH:mm} by tools/Measure{(quick ? " (quick)" : "")}. Machine units (MU); ppm = 10⁻⁶.");
Line();

// ---------------------------------------------------------------------------------------------
Line("## 1. Integration method and frame rate (D6), default formats");
Line();
Line("Undamped oscillators, x0 = 0.8: amplitude = largest |x| in the last period, against x0. Frequency error");
Line("against the ideal potentiometer setting (all errors) and against the rounded coefficient (the method alone).");
Line();
Line("| Oscillator | ω·h at 1 MHz | Run | Method | Frame | Amplitude error | Frequency error | Frequency error, method alone |");
Line("|---|---|---|---|---|---|---|---|");
var oscillators = new (string Name, int K0, int W1, int W2, double A1, double Seconds)[]
{
    ("1 Hz", 10, 1, 1, Math.Pow(2 * Math.PI, 2) / 100, longRun),
    ("100 Hz", 1000, 1, 1, Math.Pow(200 * Math.PI, 2) / 1e6, longRun / 10),
    ("1.59 kHz (ω = 10⁴/s)", 1000, 10, 10, 1.0, 0.1),
};
foreach (var o in oscillators)
    foreach (var h in frames)
        foreach (var m in methods)
        {
            var r = Oscillator(o.K0, o.W1, o.W2, o.A1, 0.8, o.Seconds, m, Formats.Default with { FrameSeconds = h });
            double w = o.K0 * Math.Sqrt(o.W1 * o.W2 * o.A1);
            Line($"| {o.Name} | {w * 1e-6:0.0e+0} | {o.Seconds:0.##} s | {m} | {h * 1e6:0} µs | {Ppm(r.Amplitude)} | {Ppm(r.Frequency)} | {Ppm(r.MethodFrequency)} |");
        }
Line();

Line("Damped oscillator (1 Hz, ζ = 0.1, x0 = 0.8) against the exact solution over 10 s: largest |error|.");
Line();
Line("| Method | Frame | Largest error |");
Line("|---|---|---|");
foreach (var h in frames)
    foreach (var m in methods)
        Line($"| {m} | {h * 1e6:0} µs | {Damped(m, Formats.Default with { FrameSeconds = h }):0.0e+0} MU |");
Line();

Line("Van der Pol (μ = 1, period about 1.06 s) against the RK4 reference: limit cycle between 10 s and 20 s.");
Line();
Line("| Method | Frame | Period error | Amplitude error | Overloads |");
Line("|---|---|---|---|---|");
var vdpRef = VanDerPolReference();
foreach (var h in frames)
    foreach (var m in methods)
    {
        var r = VanDerPol(m, Formats.Default with { FrameSeconds = h });
        Line($"| {m} | {h * 1e6:0} µs | {Ppm(r.Period / vdpRef.Period - 1)} | {Ppm(r.Amplitude / vdpRef.Amplitude - 1)} | {r.Overloads} |");
    }
Line($"Reference: period {vdpRef.Period:0.000000} s, amplitude {vdpRef.Amplitude:0.000000} MU.");
Line();

Line("Lorenz (chaotic): time until X differs from the RK4 reference by more than 0.01 MU. Two references");
Line("(RK4 with 10 µs and 5 µs steps) show how long any computation can agree at all.");
Line();
Line("| Method | Frame | Agrees until | Peak X, Y, Z | Overloads |");
Line("|---|---|---|---|---|");
var lorenzRef = LorenzTrace(null, 1e-5);
var lorenzRef2 = LorenzTrace(null, 5e-6);
Line($"| RK4 5 µs (reference 2) | — | {Agreement(lorenzRef, lorenzRef2):0.00} s | | |");
foreach (var h in frames)
    foreach (var m in methods)
    {
        var e = new Engine(Translator.Build(Examples.Lorenz(), Formats.Default with { FrameSeconds = h }), m);
        var trace = LorenzTrace(e, h);
        Line($"| {m} | {h * 1e6:0} µs | {Agreement(lorenzRef, trace):0.00} s | {e.Peak("IX"):0.00}, {e.Peak("IY"):0.00}, {e.Peak("IZ"):0.00} | {Overloads(e)} |");
    }
Line();

// ---------------------------------------------------------------------------------------------
Line("## 2. Number formats (D2), 1 MHz");
Line();
Line($"1 Hz oscillator over {longRun:0} s and damped oscillator over 10 s, for the two candidate methods.");
Line();
Line("| Formats | Method | Amplitude error | Frequency error | Damped: largest error |");
Line("|---|---|---|---|---|");
var variants = new[]
{
    Formats.Default,
    Formats.Default with { CoefFrac = 16 },
    Formats.Default with { CoefFrac = 24 },
    Formats.Default with { StateFrac = 40 },
    Formats.Default with { StateFrac = 38 },
    Formats.Default with { StateFrac = 54 },
    Formats.Default with { ValueFrac = 24, StateFrac = 40 },
};
foreach (var f in variants)
    foreach (var m in new[] { Integration.SemiImplicit, Integration.Heun })
    {
        var r = Oscillator(10, 1, 1, Math.Pow(2 * Math.PI, 2) / 100, 0.8, longRun, m, f);
        string name = $"V{f.ValueFrac} C{f.CoefFrac} S{f.StateFrac}{(f == Formats.Default ? " (proposal)" : "")}";
        Line($"| {name} | {m} | {Ppm(r.Amplitude)} | {Ppm(r.Frequency)} | {Damped(m, f):0.0e+0} MU |");
    }
Line();
Line("V = value fraction bits (Q2.V), C = coefficient fraction bits (Q5.C), S = integrator state fraction bits (Q2.S).");
Line();
Line("Small inputs: a constant analog input into an integrator with time scale 1 for 1 s, error of the result.");
Line("The state increment per frame is input x h in state LSB; it is rounded every frame.");
Line();
var smallInputs = new[] { 1e-2, 1e-3, 1e-4, 1e-5, 1e-6, 1e-7 };
Line("| State format | " + string.Join(" | ", smallInputs.Select(u => $"{u:0e+0} MU")) + " |");
Line("|---|" + string.Concat(smallInputs.Select(_ => "---|")));
foreach (int sf in new[] { 38, 40, 46, 54 })
{
    var f = Formats.Default with { StateFrac = sf };
    Line($"| Q2.{sf} ({sf + 2} bits){(sf == 46 ? " (proposal)" : "")} | " + string.Join(" | ", smallInputs.Select(u => $"{SmallInput(Integration.SemiImplicit, f, u) * 100:+0.0000;-0.0000;0.0000} %")) + " |");
}
Line();

// ---------------------------------------------------------------------------------------------
Line("## 3. Capacity and simulator speed");
Line();
var full = Capacity.Default;
int worst = full.Integrators * (full.InputsPerAmplifier + full.InitialConditionInputs)
            + full.Summers * full.InputsPerAmplifier + full.Multipliers * 2 + full.Functions + full.Comparators * 4;
Line($"Every element of the proposal with all inputs used: {worst} input terms per frame, plus 4 DAC outputs");
Line($"= {worst + 4}. One MAC lane at 200 MHz has room for 200 per 1 µs frame, two lanes for 400.");
Line();
Line("| Example | Elements in the table | Input terms | Clocks (2 lanes) | C# simulator, Semi-implicit | C# simulator, Heun |");
Line("|---|---|---|---|---|---|");
foreach (var (name, patch) in new[] { ("Oscillator", Examples.Oscillator(1, 0.8)), ("Van der Pol", Examples.VanDerPol()), ("Lorenz", Examples.Lorenz()) })
{
    var t = Translator.Build(patch);
    Line($"| {name} | {t.Entries.Length} | {t.Terms.Length} | {t.Clocks()} | {Speed(t, Integration.SemiImplicit)} | {Speed(t, Integration.Heun)} |");
}
Line();
Line("Simulator speed as a multiple of real time at 1 MHz (1.00 = 1 million frames per second), one core of the PC.");

var outPath = Path.Combine(FindRoot(), "design", "phase1-results.md");
File.WriteAllText(outPath, md.ToString());
Console.WriteLine($"\nwritten: {outPath}");
return;

// ---- scenarios ----------------------------------------------------------------------------------

static (double Amplitude, double Frequency, double MethodFrequency) Oscillator(
    int k0, int w1, int w2, double a1, double x0, double seconds, Integration m, Formats f)
{
    var table = Translator.Build(Examples.Oscillator(k0, w1, w2, a1, 0, x0), f);
    var e = new Engine(table, m);
    Start(e);
    double w = k0 * Math.Sqrt(w1 * w2 * a1);
    // the coefficient the engine really uses for w1·a1 (I1's first input)
    var i1 = table.Entries.Single(x => x.Name == "I1");
    double c1 = table.Terms[i1.FirstTerm + i1.SplitCount].Coefficient / Math.Pow(2, f.CoefFrac);
    double wq = k0 * Math.Sqrt(w2 * c1);
    long total = (long)Math.Round(seconds / f.FrameSeconds);
    long lastPeriod = Math.Min(total, (long)Math.Ceiling(2 * Math.PI / w / f.FrameSeconds) + 1);
    e.Step(total - lastPeriod);
    double peak = 0;
    for (long i = 0; i < lastPeriod; i++)
    {
        e.Step();
        peak = Math.Max(peak, Math.Abs(e.Read("I2")));
    }
    double t = e.RunTime;
    double x = -e.Read("I2"), s = -e.Read("I1") * k0 * w2 / w;
    double phase = Math.Atan2(s, x);
    double Error(double omega) => Math.IEEERemainder(phase - Math.IEEERemainder(omega * t, 2 * Math.PI), 2 * Math.PI) / (omega * t);
    return (peak / x0 - 1, Error(w), Error(wq));
}

/// <summary>A tiny input integrated slowly: shows the resolution of the state and of the values.</summary>
static double SmallInput(Integration m, Formats f, double input)
{
    var p = new Patch();
    p.Reference("+1", 1);
    p.Input("A0");
    p.Integrator("I1").In("A0");
    var e = new Engine(Translator.Build(p, f), m);
    e.SetInput("A0", input);
    Start(e);
    e.Step((long)Math.Round(1 / f.FrameSeconds));
    double expected = -f.ToMachineUnits(f.ToValue(input)) * e.RunTime;   // the input as the ADC delivers it
    return e.Read("I1") / expected - 1;
}

static double Damped(Integration m, Formats f)
{
    const double x0 = 0.8, zeta = 0.1;
    double w = 2 * Math.PI, wd = w * Math.Sqrt(1 - zeta * zeta);
    var e = new Engine(Translator.Build(Examples.Oscillator(1, x0, zeta), f), m);
    Start(e);
    long perMs = (long)Math.Round(1e-3 / f.FrameSeconds);
    double worst = 0;
    for (int ms = 1; ms <= 10_000; ms++)
    {
        e.Step(perMs);
        double t = e.RunTime;
        double exact = x0 * Math.Exp(-zeta * w * t) * (Math.Cos(wd * t) + zeta / Math.Sqrt(1 - zeta * zeta) * Math.Sin(wd * t));
        worst = Math.Max(worst, Math.Abs(-e.Read("I2") - exact));
    }
    return worst;
}

static (double Period, double Amplitude, string Overloads) VanDerPol(Integration m, Formats f)
{
    var e = new Engine(Translator.Build(Examples.VanDerPol(), f), m);
    Start(e);
    long n = (long)Math.Round(20 / f.FrameSeconds);
    var crossings = new List<double>();
    double previous = e.Read("S1"), peak = 0;
    for (long i = 1; i <= n; i++)
    {
        e.Step();
        double x = e.Read("S1"), t = e.RunTime;
        if (t >= 10)
        {
            if (previous < 0 && x >= 0)
                crossings.Add(t - f.FrameSeconds * x / (x - previous));
            peak = Math.Max(peak, x);
        }
        previous = x;
    }
    return ((crossings[^1] - crossings[0]) / (crossings.Count - 1), peak, Overloads(e));
}

static (double Period, double Amplitude) VanDerPolReference()
{
    var r = new ReferenceSimulator(Translator.Build(Examples.VanDerPol()));
    const double dt = 1e-6;
    var crossings = new List<double>();
    double previous = r.Read("S1"), peak = 0;
    r.RunTo(10, 1e-5);
    previous = r.Read("S1");
    while (r.Time < 20 - 1e-12)
    {
        r.RunTo(r.Time + dt, dt);
        double x = r.Read("S1");
        if (previous < 0 && x >= 0)
            crossings.Add(r.Time - dt * x / (x - previous));
        peak = Math.Max(peak, x);
        previous = x;
    }
    return ((crossings[^1] - crossings[0]) / (crossings.Count - 1), peak);
}

/// <summary>X every millisecond for 30 s, from the engine or (engine null) from the RK4 reference with step dt.</summary>
static double[] LorenzTrace(Engine? e, double dt)
{
    var trace = new double[30_000];
    if (e is null)
    {
        var r = new ReferenceSimulator(Translator.Build(Examples.Lorenz()));
        for (int ms = 1; ms <= trace.Length; ms++)
        {
            r.RunTo(ms / 1000.0, dt);
            trace[ms - 1] = -r.Read("IX");
        }
        return trace;
    }
    Start(e);
    long perMs = (long)Math.Round(1e-3 / dt);
    for (int ms = 1; ms <= trace.Length; ms++)
    {
        e.Step(perMs);
        trace[ms - 1] = -e.Read("IX");
    }
    return trace;
}

static double Agreement(double[] a, double[] b)
{
    for (int i = 0; i < a.Length; i++)
        if (Math.Abs(a[i] - b[i]) > 0.01)
            return (i + 1) / 1000.0;
    return a.Length / 1000.0;
}

static string Speed(Table t, Integration m)
{
    var e = new Engine(t, m);
    Start(e);
    e.Step(100_000);
    var sw = Stopwatch.StartNew();
    e.Step(1_000_000);
    return $"{1.0 / sw.Elapsed.TotalSeconds:0.00}";
}

static void Start(Engine e)
{
    e.SetMode(Mode.IC);
    e.Step();
    e.SetMode(Mode.OP);
}

static string Overloads(Engine e) => e.OverloadedElements.Any() ? string.Join(" ", e.OverloadedElements) : "none";

static string Ppm(double relative) => $"{Math.Round(relative * 1e6, 3) + 0.0:+0.000;-0.000;0.000} ppm";

static string FindRoot()
{
    var d = new DirectoryInfo(AppContext.BaseDirectory);
    while (d is not null && !File.Exists(Path.Combine(d.FullName, "AnalogComputer.slnx")))
        d = d.Parent;
    return d?.FullName ?? throw new InvalidOperationException("repository root not found");
}
