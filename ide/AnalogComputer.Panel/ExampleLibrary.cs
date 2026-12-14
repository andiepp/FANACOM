using AnalogComputer.Engine;

namespace AnalogComputer.Panel;

/// <summary>
/// The example library (design 6.7). Each problem is scaled into machine units by the classic rules;
/// the description gives the equations and the scaling, as a textbook would.
/// </summary>
public static class ExampleLibrary
{
    /// <summary>An example; Board: the machine it needs (null: any), as its patch has elements only that board has.</summary>
    public sealed record Example(string Title, Func<PanelDocument> Build, BoardProfile? Board = null);

    public static IReadOnlyList<Example> All { get; } =
    [
        new("Harmonic oscillator", HarmonicOscillator),
        new("Damped mass-spring system", DampedMassSpring),
        new("Pendulum (sin from a function generator)", Pendulum),
        new("Van der Pol oscillator", VanDerPol),
        new("Duffing oscillator (forced, chaotic)", Duffing),
        new("Lorenz attractor", Lorenz),
        new("Rössler attractor", Rossler),
        new("Predator and prey (Lotka-Volterra)", PredatorPrey),
        new("Bouncing ball (comparator)", BouncingBall),
        new("Heat conduction in a rod", HeatConduction),
        new("Low-pass filter (signal generator)", LowPassFilter),
        new("Switch, lag and LED (the board's own)", SwitchAndLed),
        new("MAX1000: tilt the board", TiltTheBoard, BoardProfile.Max1000),
    ];

    /// <summary>A small helper to write patches by hand: places elements on a grid and plugs cords.</summary>
    private sealed class Builder(string title, string description)
    {
        public PanelDocument Doc { get; } = new() { Title = title, Description = description };

        // the grid of the examples: columns 120 wide, rows 90 high, with a margin
        private static double Col(double c) => 40 + c * 120;
        private static double Row(double r) => 40 + r * 90;

        public string Ref(string name, double c, double r, int sign = 1) =>
            Place(name, ElementKind.Reference, c, r, e => e.Setting = sign);

        public string Int(string name, double c, double r, int k0) =>
            Place(name, ElementKind.Integrator, c, r, e => e.TimeScale = k0);

        public string Sum(string name, double c, double r) => Place(name, ElementKind.Summer, c, r);

        public string Pot(string name, double c, double r, double a, string? label = null) =>
            Place(name, ElementKind.Potentiometer, c, r, e =>
            {
                e.Setting = Math.Round(a, 6);
                e.Label = label;
            });

        /// <summary>A potentiometer as a named parameter (design 6.10): its value in its own units, full scale at the maximum.</summary>
        public string Parameter(string name, double c, double r, string label, double value, double maximum, string? unit = null, double? minimum = null) =>
            Place(name, ElementKind.Potentiometer, c, r, e =>
            {
                Panel.Parameter.Set(e, label, unit, minimum, maximum);
                e.Setting = Panel.Parameter.SettingFor(e, value).Setting;
            });

        public string Mul(string name, double c, double r) => Place(name, ElementKind.Multiplier, c, r);

        public string Fun(string name, double c, double r, string function) =>
            Place(name, ElementKind.Function, c, r, e => e.Function = function);

        public string Cmp(string name, double c, double r) => Place(name, ElementKind.Comparator, c, r);

        public string Gen(string name, double c, double r, Waveform w, double hz, double amplitude) =>
            Place(name, ElementKind.Generator, c, r, e =>
            {
                e.Waveform = w;
                e.Frequency = hz;
                e.Setting = amplitude;
            });

        public string Place(string name, ElementKind kind, double c, double r, Action<PanelElement>? set = null)
        {
            var e = new PanelElement { Name = name, Kind = kind, X = Col(c), Y = Row(r) };
            if (kind == ElementKind.Function)
                e.Function = Functions.All[0].Name;
            set?.Invoke(e);
            Doc.Elements.Add(e);
            return name;
        }

        public Builder Cord(string from, string to, string port, int weight = 1)
        {
            Doc.Connect(from, to, port, weight);
            return this;
        }

        public Builder Scope(params string?[] channels)
        {
            for (int i = 0; i < 4; i++)
                Doc.Scope.Channels[i] = i < channels.Length ? channels[i] : null;
            return this;
        }

        public Builder Xy(int x = 0, int y = 1)
        {
            Doc.Scope.Display = ScopeDisplay.XY;
            Doc.Scope.XChannel = x;
            Doc.Scope.YChannel = y;
            return this;
        }

        public Builder Run(double opSeconds, double icSeconds = 0.01, double window = 0)
        {
            Doc.Run.OpSeconds = opSeconds;
            Doc.Run.IcSeconds = icSeconds;
            Doc.Run.Mode = RunMode.Repetitive;
            Doc.Scope.Window = window;
            return this;
        }
    }

    // -------------------------------------------------------------------------------------------

    /// <summary>ẍ = -ω² x with ω = 2π (1 Hz): two integrators and an inverter.</summary>
    public static PanelDocument HarmonicOscillator()
    {
        var b = new Builder("Harmonic oscillator",
            "ẍ = −ω²·x, ω = 2π/s (1 Hz), x(0) = 0.8.\n" +
            "I1 gives v = ẋ/10, I2 gives −x, S1 gives x. Time scale k0 = 10 on both integrators, " +
            "so P1 = ω²/100 = 0.395. P2 sets x(0).");
        b.Ref("R1", 0, 0);
        b.Pot("P2", 1, 0, 0.8, "x(0)");
        b.Int("I1", 2, 1, 10);
        b.Int("I2", 3, 1, 10);
        b.Sum("S1", 4, 1);
        b.Pot("P1", 3, 2.6, 4 * Math.PI * Math.PI / 100, "ω²/100");
        b.Cord("R1", "P2", "in").Cord("P2", "I2", "ic")
         .Cord("P1", "I1", "in1").Cord("I1", "I2", "in1").Cord("I2", "S1", "in1").Cord("S1", "P1", "in")
         .Scope("S1", "I1").Run(3);
        return b.Doc;
    }

    /// <summary>ẍ + 2ζω ẋ + ω² x = 0, ω = 2π, ζ = 0.1.</summary>
    public static PanelDocument DampedMassSpring()
    {
        var b = new Builder("Damped mass-spring system",
            "m·ẍ + d·ẋ + k·x = 0 with ω = √(k/m) = 2π/s and damping ζ = 0.1, x(0) = 0.8.\n" +
            "I1 gives v = ẋ/10, I2 gives −x, S1 gives x. With m = 1 kg, P1 is the spring k = ω² (a = k / 100 N/m) " +
            "and P2 the damper d = 2ζω (a = d / 10 N·s/m): named parameters, their values on the dials. " +
            "Turn P2 while the problem runs: 0 gives the undamped oscillator; critical damping, d = 12.57 N·s/m, is past the dial's end.");
        b.Ref("R1", 0, 0);
        b.Parameter("P3", 1, 0, "x(0)", 0.8, 1, "m");
        b.Int("I1", 2, 1, 10);
        b.Int("I2", 3, 1, 10);
        b.Sum("S1", 4, 1);
        b.Parameter("P1", 3, 2.6, "k spring", 4 * Math.PI * Math.PI, 100, "N/m");
        b.Parameter("P2", 1, 2, "d damping", 2 * 0.1 * 2 * Math.PI, 10, "N·s/m");
        b.Cord("R1", "P3", "in").Cord("P3", "I2", "ic")
         .Cord("P1", "I1", "in1").Cord("P2", "I1", "in2").Cord("I1", "P2", "in")
         .Cord("I1", "I2", "in1").Cord("I2", "S1", "in1").Cord("S1", "P1", "in")
         .Scope("S1", "I1").Run(5);
        return b.Doc;
    }

    /// <summary>θ̈ = -(g/L) sin θ, θ = π X, small-angle frequency 1 Hz, released at 162°.</summary>
    public static PanelDocument Pendulum()
    {
        var b = new Builder("Pendulum",
            "θ̈ = −(g/L)·sin θ with g/L = (2π/s)², released from rest at θ(0) = 0.9·π (162°).\n" +
            "Scaling θ = π·X, so the function generator F1 = sin(πx) gives sin θ. " +
            "I1 gives V = Ẋ/10, I2 gives −X, S1 gives X. P1 = (g/L)/(100·π) = 0.126. " +
            "The large swing takes about twice as long as the small-angle period of 1 s; turn P2 down to see the period shrink.");
        b.Ref("R1", 0, 0);
        b.Pot("P2", 1, 0, 0.9, "θ(0)/π");
        b.Int("I1", 2, 1, 10);
        b.Int("I2", 3, 1, 10);
        b.Sum("S1", 4, 1);
        b.Fun("F1", 4, 2.6, "sin(πx)");
        b.Pot("P1", 2, 2.6, 4 * Math.PI / 100, "g/L");
        b.Cord("R1", "P2", "in").Cord("P2", "I2", "ic")
         .Cord("P1", "I1", "in1").Cord("I1", "I2", "in1").Cord("I2", "S1", "in1")
         .Cord("S1", "F1", "x").Cord("F1", "P1", "in")
         .Scope("S1", "I1").Run(5);
        return b.Doc;
    }

    /// <summary>ẍ = μ(1 - x²)ẋ - x, scaled x = 2.5 X, τ = 2π t, μ = 1.</summary>
    public static PanelDocument VanDerPol()
    {
        double w0 = 2 * Math.PI, mu = 1, s = 2.5;
        var b = new Builder("Van der Pol oscillator",
            "x'' = μ·(1 − x²)·x' − x in τ, with μ = 1, τ = 2π·t (period about 1 s), x(0) = 1.\n" +
            "Scaling x = 2.5·X (the limit cycle reaches x = 2). I1 gives V = Ẋ/10, I2 gives −X, S1 gives X, S2 gives −V. " +
            "M1 = X², M2 = V·X². P1 = ω0²/100, P2 = ω0·μ/10 (negative damping), P3 = ω0·μ·2.5²/100 into weight 10 (the nonlinear damping). " +
            "XY display: the limit cycle. Turn P2 and P3 together to change μ.");
        b.Ref("R1", 0, 0);
        b.Pot("P4", 1, 0, 0.4, "x(0)");
        b.Int("I1", 2, 1, 10);
        b.Int("I2", 3, 1, 10);
        b.Sum("S1", 4, 1);
        b.Sum("S2", 3, 2.6);
        b.Mul("M1", 5, 2.6);
        b.Mul("M2", 4, 3.8);
        b.Pot("P1", 1, 1, w0 * w0 / 100, "ω0²");
        b.Pot("P2", 1, 2.6, w0 * mu / 10, "μ");
        b.Pot("P3", 1, 3.8, w0 * mu * s * s / 100, "μ·x²");
        b.Cord("R1", "P4", "in").Cord("P4", "I2", "ic")
         .Cord("P1", "I1", "in1").Cord("P2", "I1", "in2").Cord("P3", "I1", "in3", 10)
         .Cord("I1", "I2", "in1").Cord("I2", "S1", "in1").Cord("I1", "S2", "in1")
         .Cord("S1", "M1", "x1").Cord("S1", "M1", "x2").Cord("M1", "M2", "x1").Cord("I1", "M2", "x2")
         .Cord("S1", "P1", "in").Cord("S2", "P2", "in").Cord("M2", "P3", "in")
         .Scope("S1", "I1").Xy().Run(4);
        return b.Doc;
    }

    /// <summary>x'' + δx' - x + x³ = γ cos(ωτ), δ = 0.3, γ = 0.5, ω = 1.2; x = 2X, x' = 2V, τ = 10 t.</summary>
    public static PanelDocument Duffing()
    {
        var b = new Builder("Duffing oscillator",
            "x'' + δ·x' − x + x³ = γ·cos(ω·τ) with δ = 0.3, γ = 0.5, ω = 1.2: a ball in a double well, shaken; chaotic.\n" +
            "Scaling x = 2·X, x' = 2·V, τ = 10·t (k0 = 10). Then V' = −δ·V + X − 4·X³ + (γ/2)·cos. " +
            "I1 gives −V, I2 gives X, M1 = X², M2 = X³, S1 = −X³. The forcing comes from a second oscillator " +
            "(I3, I4, S2) at ω = 1.2 (P5 = 0.144 into weight 10), amplitude 0.7, scaled by P4.");
        b.Ref("R1", 0, 0, -1);
        b.Ref("R2", 0, 4.4);
        b.Pot("P6", 1, 0, 0.5, "x(0)/2");
        b.Int("I1", 2, 1, 10);
        b.Int("I2", 3, 1, 10);
        b.Mul("M1", 4, 2.2);
        b.Mul("M2", 5, 2.2);
        b.Sum("S1", 5, 3.2);
        b.Pot("P1", 1, 1, 0.3, "δ damping");
        b.Pot("P2", 1, 1.8, 1, "−x spring");
        b.Pot("P3", 1, 2.6, 0.4, "x³");
        b.Pot("P4", 1, 3.4, 0.25 / 0.7, "γ forcing");
        b.Int("I3", 2, 4.4, 10);
        b.Int("I4", 3, 4.4, 10);
        b.Sum("S2", 4, 4.4);
        b.Pot("P5", 3, 5.6, 0.144, "ω²");
        b.Pot("P7", 1, 4.4, 0.7, "amplitude");
        b.Cord("R1", "P6", "in").Cord("P6", "I2", "ic")
         .Cord("P1", "I1", "in1").Cord("P2", "I1", "in2").Cord("P3", "I1", "in3", 10).Cord("P4", "I1", "in4")
         .Cord("I1", "P1", "in").Cord("I2", "P2", "in")
         .Cord("I1", "I2", "in1").Cord("I2", "M1", "x1").Cord("I2", "M1", "x2").Cord("M1", "M2", "x1").Cord("I2", "M2", "x2")
         .Cord("M2", "S1", "in1").Cord("S1", "P3", "in")
         .Cord("R2", "P7", "in").Cord("P7", "I4", "ic")
         .Cord("P5", "I3", "in1", 10).Cord("I3", "I4", "in1").Cord("I4", "S2", "in1").Cord("S2", "P5", "in")
         .Cord("S2", "P4", "in")
         .Scope("I2", "I1", "S2").Xy().Run(20);
        return b.Doc;
    }

    /// <summary>Lorenz σ = 10, ρ = 28, β = 8/3, x = 25 X, y = 30 Y, z = 60 Z, in real seconds.</summary>
    public static PanelDocument Lorenz()
    {
        var b = new Builder("Lorenz attractor",
            "ẋ = σ·(y − x), ẏ = x·(ρ − z) − y, ż = x·y − β·z with σ = 10, ρ = 28, β = 8/3, in real seconds.\n" +
            "Scaling x = 25·X, y = 30·Y, z = 60·Z, time scale k0 = 10. Then Ẋ = 10·(1.2·Y − X), " +
            "Ẏ = 23.3·X − 50·X·Z − Y, Ż = 12.5·X·Y − 2.67·Z. I1, I2, I3 give −X, −Y, −Z; S1, S2, S3 invert them; " +
            "M1 = −X·Z, M2 = X·Y. XY display: X against Z, the butterfly.");
        b.Ref("R1", 0, 0);
        b.Pot("P1", 1, 0, 1.0 / 25, "x(0)");
        b.Pot("P2", 1, 0.8, 1.0 / 30, "y(0)");
        b.Pot("P3", 1, 1.6, 1.0 / 60, "z(0)");
        b.Int("I1", 3, 0.5, 10);
        b.Int("I2", 3, 2.3, 10);
        b.Int("I3", 3, 4.1, 10);
        b.Sum("S1", 4, 0.5);
        b.Sum("S2", 4, 2.3);
        b.Sum("S3", 4, 4.1);
        b.Mul("M1", 5, 3.2);
        b.Mul("M2", 5, 5);
        b.Pot("P4", 2, 0, 0.12, "σ·y");
        b.Pot("P5", 2, 0.8, 1, "σ·x");
        b.Pot("P6", 2, 1.9, 7.0 / 30, "ρ");
        b.Pot("P7", 2, 2.7, 0.5, "x·z");
        b.Pot("P8", 2, 3.5, 0.1, "y");
        b.Pot("P9", 2, 4.3, 0.125, "x·y");
        b.Pot("P10", 2, 5.1, 0.8 / 3, "β");
        b.Cord("R1", "P1", "in").Cord("R1", "P2", "in").Cord("R1", "P3", "in")
         .Cord("P1", "I1", "ic").Cord("P2", "I2", "ic").Cord("P3", "I3", "ic")
         .Cord("S2", "P4", "in").Cord("I1", "P5", "in").Cord("P4", "I1", "in1", 10).Cord("P5", "I1", "in2")
         .Cord("S1", "P6", "in").Cord("M1", "P7", "in").Cord("I2", "P8", "in")
         .Cord("P6", "I2", "in1", 10).Cord("P7", "I2", "in2", 10).Cord("P8", "I2", "in3")
         .Cord("M2", "P9", "in").Cord("I3", "P10", "in").Cord("P9", "I3", "in1", 10).Cord("P10", "I3", "in2")
         .Cord("I1", "S1", "in1").Cord("I2", "S2", "in1").Cord("I3", "S3", "in1")
         .Cord("I1", "M1", "x1").Cord("S3", "M1", "x2").Cord("S1", "M2", "x1").Cord("S2", "M2", "x2")
         .Scope("S1", "S3", "S2").Xy(0, 1).Run(20);
        return b.Doc;
    }

    /// <summary>Rössler a = b = 0.2, c = 5.7; x = 15 X, y = 15 Y, z = 30 Z; τ = 10 t.</summary>
    public static PanelDocument Rossler()
    {
        var b = new Builder("Rössler attractor",
            "x' = −y − z, y' = x + a·y, z' = b + z·(x − c) with a = b = 0.2, c = 5.7.\n" +
            "Scaling x = 15·X, y = 15·Y, z = 30·Z, τ = 10·t (k0 = 10). Then X' = −Y − 2·Z, Y' = X + 0.2·Y, " +
            "Z' = 0.0067 + 15·X·Z − 5.7·Z. I1, I2, I3 give −X, −Y, −Z; S1 = X, S2 = Y; M1 = X·Z (from −X and −Z). " +
            "P7 feeds X·Z into two inputs of weight 10. XY display: X against Y.");
        b.Ref("R1", 0, 0);
        b.Pot("P1", 1, 0, 1.0 / 15, "x(0)");
        b.Pot("P2", 1, 0.8, 1.0 / 15, "y(0)");
        b.Int("I1", 3, 0.5, 10);
        b.Int("I2", 3, 2.3, 10);
        b.Int("I3", 3, 4.1, 10);
        b.Sum("S1", 4, 0.5);
        b.Sum("S2", 4, 2.3);
        b.Mul("M1", 4, 4.1);
        b.Pot("P3", 2, 0.4, 0.2, "z");
        b.Pot("P4", 2, 2.1, 0.2, "a");
        b.Pot("P5", 1, 3.4, 0.2 / 30, "b");
        b.Pot("P6", 2, 3.6, 0.57, "c");
        b.Pot("P7", 2, 4.6, 0.75, "x·z");
        b.Cord("R1", "P1", "in").Cord("R1", "P2", "in").Cord("P1", "I1", "ic").Cord("P2", "I2", "ic")
         .Cord("I2", "I1", "in1").Cord("I3", "P3", "in").Cord("P3", "I1", "in2", 10)
         .Cord("S1", "I2", "in1").Cord("S2", "P4", "in").Cord("P4", "I2", "in2")
         .Cord("R1", "P5", "in").Cord("P5", "I3", "in1").Cord("I3", "P6", "in").Cord("P6", "I3", "in2", 10)
         .Cord("M1", "P7", "in").Cord("P7", "I3", "in3", 10).Cord("P7", "I3", "in4", 10)
         .Cord("I1", "S1", "in1").Cord("I2", "S2", "in1").Cord("I1", "M1", "x1").Cord("I3", "M1", "x2")
         .Scope("S1", "S2", "I3").Xy(0, 1).Run(30);
        return b.Doc;
    }

    /// <summary>ẋ = αx - βxy, ẏ = δxy - γy; α = 2/3, β = 4/3, δ = γ = 1; x = 2.5 X, y = 2.5 Y; τ = 10 t.</summary>
    public static PanelDocument PredatorPrey()
    {
        var b = new Builder("Predator and prey",
            "Lotka-Volterra: x' = α·x − β·x·y (prey), y' = δ·x·y − γ·y (predators), α = 2/3, β = 4/3, δ = γ = 1, x(0) = y(0) = 1.\n" +
            "Scaling x = 2.5·X, y = 2.5·Y, τ = 10·t (k0 = 10). Then X' = α·X − 2.5β·X·Y, Y' = 2.5δ·X·Y − γ·Y. " +
            "I1 and I2 give −X and −Y, S1 = X, M1 = X·Y, S2 = −X·Y. Channel C shows −Y. Each starting value gives another closed orbit.");
        b.Ref("R1", 0, 0);
        b.Pot("P1", 1, 0, 0.4, "prey(0)");
        b.Pot("P2", 1, 3.2, 0.4, "predators(0)");
        b.Int("I1", 3, 0.6, 10);
        b.Int("I2", 3, 3.2, 10);
        b.Sum("S1", 4, 0.6);
        b.Mul("M1", 4, 1.9);
        b.Sum("S2", 5, 1.9);
        b.Pot("P3", 2, 0, 2.0 / 3, "α births");
        b.Pot("P4", 2, 1.2, 1.0 / 3, "β eaten");
        b.Pot("P5", 2, 2.5, 0.25, "δ food");
        b.Pot("P6", 2, 3.7, 1, "γ deaths");
        b.Cord("R1", "P1", "in").Cord("R1", "P2", "in").Cord("P1", "I1", "ic").Cord("P2", "I2", "ic")
         .Cord("S1", "P3", "in").Cord("P3", "I1", "in1").Cord("S2", "P4", "in").Cord("P4", "I1", "in2", 10)
         .Cord("M1", "P5", "in").Cord("P5", "I2", "in1", 10).Cord("I2", "P6", "in").Cord("P6", "I2", "in2")
         .Cord("I1", "S1", "in1").Cord("I1", "M1", "x1").Cord("I2", "M1", "x2").Cord("M1", "S2", "in1")
         .Scope("S1", "M1", "I2").Run(4);
        return b.Doc;
    }

    /// <summary>A ball falls from 0.9 m and bounces on a stiff, damped floor (comparator switches the floor in).</summary>
    public static PanelDocument BouncingBall()
    {
        var b = new Builder("Bouncing ball",
            "A ball falls from h(0) = 0.9 m (g = 9.81 m/s²) onto a stiff, damped floor: below h = 0 the floor pushes back " +
            "with −K·h − D·v (contact about 30 ms, coefficient of restitution 0.8).\n" +
            "Scaling h = H (1 MU = 1 m), v = 5·V. I1 (k0 = 1000) gives −V, I2 (k0 = 10) gives H, S1 = V. " +
            "The comparator C1 gives the floor force S2 (a tenth of it, into weight 10) while c = H < 0, and 0 (an open jack) above the floor. " +
            "P1 is gravity, P2 the floor's stiffness, P3 its damping (the bounce height).");
        b.Ref("R1", 0, 0, -1);
        b.Pot("P4", 1, 0, 0.9, "h(0)");
        b.Pot("P1", 1, 1, 9.81 / 5000, "g");
        b.Int("I1", 2, 1, 1000);
        b.Sum("S1", 3, 2.4);
        b.Int("I2", 4, 1, 10);
        b.Pot("P5", 3, 1, 0.5, "v scale");
        b.Pot("P2", 4, 2.4, 0.22, "floor K");
        b.Pot("P3", 2, 2.4, 0.00149, "floor D");
        b.Sum("S2", 5, 2.4);
        b.Cmp("C1", 1, 3.4);
        b.Cord("R1", "P4", "in").Cord("R1", "P1", "in").Cord("P4", "I2", "ic")
         .Cord("P1", "I1", "in1").Cord("C1", "I1", "in2", 10)
         .Cord("I1", "P5", "in").Cord("P5", "I2", "in1").Cord("I1", "S1", "in1")
         .Cord("I2", "P2", "in").Cord("S1", "P3", "in").Cord("P2", "S2", "in1").Cord("P3", "S2", "in2")
         .Cord("S2", "C1", "b").Cord("I2", "C1", "c")
         .Scope("I2", "S1").Run(5);
        return b.Doc;
    }

    /// <summary>y' = (u - y)/τ driven by a square wave from the signal generator.</summary>
    public static PanelDocument LowPassFilter()
    {
        var b = new Builder("Low-pass filter",
            "A first-order low-pass filter, τ·ẏ = u − y, driven by the signal generator G1 (square wave, 1 Hz, amplitude 0.8).\n" +
            "I1 gives −y with k0 = 10: ẏ = 10·(a·u − b·y), so the time constant is τ = 1/(10·b) = 0.1 s with P2 = 1. " +
            "P1 is the gain, P2 sets the corner frequency 10·b/2π = 1.6 Hz. S1 gives y. " +
            "Turn P2 down for a slower filter, or switch G1 to sine (right click) to see the phase lag.");
        b.Gen("G1", 0, 1, Waveform.Square, 1, 0.8);
        b.Pot("P1", 1, 1, 1, "gain");
        b.Int("I1", 2, 1, 10);
        b.Sum("S1", 3, 1);
        b.Pot("P2", 2, 2.2, 1, "1/τ");
        b.Cord("G1", "P1", "in").Cord("P1", "I1", "in1").Cord("I1", "P2", "in").Cord("P2", "I1", "in2")
         .Cord("I1", "S1", "in1")
         .Scope("G1", "S1").Run(2);
        return b.Doc;
    }

    /// <summary>The board support package (design 6.11): a switch steps a first-order lag, an RGB LED fades with it.</summary>
    public static PanelDocument SwitchAndLed()
    {
        var b = new Builder("Switch, lag and LED",
            "The board's own elements: the slide switch SW0 gives a step (off 0, on +1) into a first-order lag, " +
            "ẋ = a·u − b·x with a = P1 = 0.4 and b = P2 = 0.5 (k0 = 1): τ = 1/b = 2 s, and x settles at a/b = 0.8. " +
            "I1 gives −x, S1 gives x, S2 = 1 − x.\n" +
            "SW0 starts on, so every run of REP begins with the step. The RGB LED LD4 shows x in green and 1 − x in red: " +
            "flip SW0 (click it here, or the switch on the board) " +
            "and watch the LED fade from red to green while the scope draws x (A) and 1 − x (B).");
        b.Place("SW0", ElementKind.Switch, 0, 1, e => e.Setting = 1);     // on: every run starts with the step
        b.Pot("P1", 1, 1, 0.4, "a");
        b.Int("I1", 2, 1, 1);
        b.Sum("S1", 3, 1);
        b.Pot("P2", 2, 2.2, 0.5, "b = 1/τ");
        b.Ref("R1", 3, 2.4, -1);
        b.Sum("S2", 4, 2.2);
        b.Place("LD4", ElementKind.Led, 5, 1.4);
        b.Cord("SW0", "P1", "in").Cord("P1", "I1", "in1").Cord("I1", "P2", "in").Cord("P2", "I1", "in2")
         .Cord("I1", "S1", "in1").Cord("R1", "S2", "in1").Cord("S1", "S2", "in2")
         .Cord("S1", "LD4", "g").Cord("S2", "LD4", "r")
         .Scope("S1", "S2").Run(8);
        return b.Doc;
    }

    /// <summary>A ball rolling on a plane the MAX1000's tilt sets (its accelerometer, AX), between two walls.</summary>
    public static PanelDocument TiltTheBoard()
    {
        var b = new Builder("MAX1000: tilt the board",
            "A ball rolls on a plane between two walls, and the plane is the MAX1000 itself: its accelerometer's AX is " +
            "the slope, a_x = g·sin θ (AX = a_x / 2 g at the full scale ±2 g). Tilt the board about its short side and " +
            "the ball rolls downhill, bounces off a wall and rolls back; LED7 glows while the ball is right of the middle, " +
            "LED0 while it is left of it. The scope draws x (A) and −v (B).\n" +
            "Scaling x = X (1 MU = the plane's half length), v = 10·V. I1 (k0 = 100) gives −V from the slope P1·AX, the " +
            "rolling friction P2 and the walls; I2 (k0 = 10) gives x. A wall is a stiff spring beyond |x| = 0.8: with " +
            "P7 = x/2, S1 = 0.4 − x/2 and S2 = −(x/2 + 0.4) (P3, P4: the walls at 0.8 halved); the comparators C1 and C2 " +
            "pass its force (P5, P6: the stiffness, weight 10) only while the ball is in it. S3 = −x for LED0.\n" +
            "Only the MAX1000 has the accelerometer. In SIM AX is a value you set (right click → SIM value, or the mouse " +
            "wheel): 0.1 is a slope of about 12°.");
        b.Doc.Profile = BoardProfile.Max1000;
        b.Place("AX", ElementKind.Accel, 0, 1, e => e.Setting = 0.1);
        b.Pot("P1", 1, 1, 0.056, "slope");
        b.Int("I1", 2, 1, 100);
        b.Pot("P2", 2, 2.2, 0.01, "friction");
        b.Int("I2", 3, 1, 10);
        b.Ref("R1", 3, 2.4, -1);
        b.Pot("P3", 4, 2.4, 0.4, "wall / 2");
        b.Pot("P7", 4, 1.2, 0.5, "x / 2");
        b.Sum("S1", 5, 2.2);
        b.Pot("P5", 6, 2.2, 1, "stiffness");
        b.Cmp("C1", 7, 2.2);
        b.Ref("R2", 3, 3.6, 1);
        b.Pot("P4", 4, 3.6, 0.4, "wall / 2");
        b.Sum("S2", 5, 3.4);
        b.Pot("P6", 6, 3.4, 1, "stiffness");
        b.Cmp("C2", 7, 3.4);
        b.Sum("S3", 4, 0);
        b.Place("LED7", ElementKind.Lamp, 5, 1);
        b.Place("LED0", ElementKind.Lamp, 5, 0);
        b.Cord("AX", "P1", "in").Cord("P1", "I1", "in1").Cord("I1", "P2", "in").Cord("P2", "I1", "in2")
         .Cord("C1", "I1", "in3", 10).Cord("C2", "I1", "in4", 10).Cord("I1", "I2", "in1")
         .Cord("I2", "P7", "in")
         .Cord("R1", "P3", "in").Cord("P3", "S1", "in1").Cord("P7", "S1", "in2")
         .Cord("S1", "C1", "c").Cord("S1", "P5", "in").Cord("P5", "C1", "b")
         .Cord("R2", "P4", "in").Cord("P4", "S2", "in1").Cord("P7", "S2", "in2")
         .Cord("S2", "C2", "c").Cord("S2", "P6", "in").Cord("P6", "C2", "a")
         .Cord("I2", "S3", "in1").Cord("I2", "LED7", "in").Cord("S3", "LED0", "in")
         .Scope("I2", "I1").Run(20);
        return b.Doc;
    }

    /// <summary>∂u/∂t = κ ∂²u/∂x², four inner points (method of lines), left end held at +1.</summary>
    public static PanelDocument HeatConduction()
    {
        var b = new Builder("Heat conduction in a rod",
            "∂u/∂t = κ·∂²u/∂x², by the method of lines: the rod is cut into four inner points, u_i' = k·(u_i−1 − 2·u_i + u_i+1).\n" +
            "The left end is held at u = 1 (reference R1 through P1), the right end at 0 (nothing plugged). " +
            "I1..I4 give −u1..−u4, S1..S4 give u1..u4. k = 10·0.5 /s (k0 = 10, P1..P5 = 0.5); the cord from each integrator " +
            "to itself is −2·k·u_i (weight 1, so 2·0.5). The scope shows how the heat creeps along the rod.");
        b.Ref("R1", 0, 0);
        b.Pot("P1", 1, 0, 0.5, "k");
        for (int i = 1; i <= 4; i++)
        {
            b.Int($"I{i}", 1.15 * i - 0.2, 1, 10);
            b.Sum($"S{i}", 1.15 * i - 0.2, 2.2);
            b.Pot($"P{i + 1}", 1.15 * i + 0.35, 3.2, 0.5, "k");
            b.Cord($"I{i}", $"S{i}", "in1").Cord($"S{i}", $"P{i + 1}", "in").Cord($"I{i}", $"I{i}", "in2");
        }
        b.Cord("R1", "P1", "in").Cord("P1", "I1", "in1");
        // neighbours: P(i+1) carries k·u_i to I(i-1) and I(i+1)
        b.Cord("P2", "I2", "in1");
        b.Cord("P3", "I1", "in3").Cord("P3", "I3", "in1");
        b.Cord("P4", "I2", "in3").Cord("P4", "I4", "in1");
        b.Cord("P5", "I3", "in3");
        b.Scope("S1", "S2", "S3", "S4").Run(3);
        return b.Doc;
    }
}
