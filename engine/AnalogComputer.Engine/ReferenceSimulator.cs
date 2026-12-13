namespace AnalogComputer.Engine;

/// <summary>
/// The ideal machine: the same table in double precision, exact coefficients, no limits, integrated
/// with classic fourth-order Runge-Kutta. It is the yardstick for the engine's accuracy, not a model
/// of the hardware.
/// </summary>
public sealed class ReferenceSimulator
{
    private readonly Table table;
    private readonly TableEntry[] entries;
    private readonly Term[] terms;
    private readonly int[] integrators;
    private readonly double[] values;
    private double[] state;

    public ReferenceSimulator(Table table)
    {
        this.table = table;
        entries = table.Entries;
        terms = table.Terms;
        integrators = [.. Enumerable.Range(0, entries.Length).Where(i => entries[i].Kind == OpKind.Integrator)];
        values = new double[table.SlotNames.Length];
        state = new double[integrators.Length];
        Reset();
    }

    public double Time { get; private set; }

    /// <summary>IC: every integrator takes its initial condition; time 0.</summary>
    public void Reset()
    {
        Array.Clear(values);
        foreach (var (slot, value) in table.Constants)
            values[slot] = table.Formats.ToMachineUnits(value);
        Array.Clear(state);
        // initial conditions come from references and potentiometers, possibly through summers
        for (int round = 0; round < 3; round++)
        {
            Evaluate(state, 0);
            for (int k = 0; k < integrators.Length; k++)
            {
                var e = entries[integrators[k]];
                state[k] = Sum(e.FirstTerm, e.SplitCount);
            }
        }
        Evaluate(state, 0);
        Time = 0;
    }

    public void SetInput(string name, double machineUnits) => values[table.SlotOf(name)] = machineUnits;

    public double Read(string name) => values[table.SlotOf(name)];

    /// <summary>Runs to the given time with RK4 steps of at most dt.</summary>
    public void RunTo(double time, double dt)
    {
        while (Time < time - 1e-15)
        {
            double h = Math.Min(dt, time - Time);
            StepRk4(h);
        }
    }

    private void StepRk4(double h)
    {
        int n = state.Length;
        var k1 = Derivative(state, Time);
        var s = new double[n];
        for (int i = 0; i < n; i++) s[i] = state[i] + h / 2 * k1[i];
        var k2 = Derivative(s, Time + h / 2);
        for (int i = 0; i < n; i++) s[i] = state[i] + h / 2 * k2[i];
        var k3 = Derivative(s, Time + h / 2);
        for (int i = 0; i < n; i++) s[i] = state[i] + h * k3[i];
        var k4 = Derivative(s, Time + h);
        var next = new double[n];
        for (int i = 0; i < n; i++)
            next[i] = state[i] + h / 6 * (k1[i] + 2 * k2[i] + 2 * k3[i] + k4[i]);
        state = next;
        Time += h;
        Evaluate(state, Time);
    }

    private double[] Derivative(double[] s, double t)
    {
        Evaluate(s, t);
        var d = new double[s.Length];
        for (int k = 0; k < integrators.Length; k++)
        {
            var e = entries[integrators[k]];
            d[k] = e.TimeScale * Sum(e.FirstTerm + e.SplitCount, e.TermCount - e.SplitCount);
        }
        return d;
    }

    /// <summary>Integrator outputs from the state, then the algebraic elements in table order.</summary>
    private void Evaluate(double[] s, double t)
    {
        for (int k = 0; k < integrators.Length; k++)
            values[entries[integrators[k]].OutSlot] = -s[k];
        foreach (var e in entries)
        {
            switch (e.Kind)
            {
                case OpKind.Summer:
                    values[e.OutSlot] = -Sum(e.FirstTerm, e.TermCount);
                    break;
                case OpKind.Scale:
                    values[e.OutSlot] = Term(e.FirstTerm);
                    break;
                case OpKind.Multiplier:
                    values[e.OutSlot] = Term(e.FirstTerm) * Term(e.FirstTerm + 1);
                    break;
                case OpKind.Function:
                {
                    var ft = table.Functions[e.FunctionIndex];
                    double x = Term(e.FirstTerm);
                    values[e.OutSlot] = ft.Ideal is { } fn ? fn(Math.Clamp(x, -1, 1)) : ft.Interpolate(x);
                    break;
                }
                case OpKind.Generator:
                {
                    var g = table.Generators[e.FunctionIndex];
                    double cycles = g.Frequency * t, frac = cycles - Math.Floor(cycles);
                    values[e.OutSlot] = g.Amplitude * g.Waveform switch
                    {
                        Waveform.Sine => Math.Sin(2 * Math.PI * cycles),
                        Waveform.Ramp => 2 * frac - 1,
                        _ => frac < 0.5 ? 1 : -1,
                    };
                    break;
                }
                case OpKind.Comparator:
                    values[e.OutSlot] = Sum(e.FirstTerm + 2, e.TermCount - 2) >= 0
                        ? Term(e.FirstTerm)
                        : Term(e.FirstTerm + 1);
                    break;
            }
        }
    }

    private double Term(int t) => values[terms[t].Slot] * terms[t].Exact;

    private double Sum(int first, int count)
    {
        double s = 0;
        for (int t = first; t < first + count; t++)
            s += Term(t);
        return s;
    }
}
