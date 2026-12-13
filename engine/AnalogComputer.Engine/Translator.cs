namespace AnalogComputer.Engine;

/// <summary>
/// Turns a patch into the engine's element table (design 4.2, 4.3): checks the machine's rules,
/// folds potentiometers into coefficients, gives every other element a value slot and puts the
/// elements into evaluation order.
/// </summary>
public static class Translator
{
    private static readonly int[] TimeScales = [1, 10, 100, 1000];

    /// <summary>The generator's highest frequency: 50 kHz, and at most a tenth of the frame rate (design 4.12).</summary>
    public const double MaxGeneratorFrequency = BoardProfile.MaxGeneratorFrequency;

    /// <summary>
    /// The table for the machine (design D8, 4.12): the board's shortest frame that its engine's clock count
    /// fits (Arty: 1 or 2 µs; MAX1000: 2, 5 or 10 µs). The step h is folded into the gains and phase steps,
    /// so the engine itself only gets another Period. The patch is checked against the board's machine.
    /// </summary>
    public static Table BuildForMachine(Patch patch, Formats? formats = null, BoardProfile? profile = null)
    {
        var f = formats ?? Formats.Default;
        var board = profile ?? BoardProfile.ArtyZ7;
        Table? t = null;
        int clocks = 0;
        PatchException? last = null;
        foreach (double h in board.FrameChoices)
        {
            try
            {
                t = Build(patch, f with { FrameSeconds = h });
            }
            catch (PatchException ex) when (ex.Message.Contains(" Hz; the generator", StringComparison.Ordinal))
            {
                last = ex;           // a generator too fast for this frame: a longer one will not help
                break;
            }
            clocks = board.FrameClocks(t);
            if (clocks <= board.PeriodClocks(t))
                return t;
        }
        if (last is not null)
            throw last;
        throw new PatchException($"the patch needs about {clocks} engine clocks a frame; the longest frame has {board.PeriodClocks(t!)}");
    }

    public static Table Build(Patch patch, Formats? formats = null)
    {
        var f = formats ?? Formats.Default;
        Check(patch, f);

        // value slots: every element except a potentiometer that is folded into its consumers
        var slots = new List<string>();
        foreach (var e in patch.Elements)
            if (e.Kind != ElementKind.Potentiometer || e.Probed)
                slots.Add(e.Name);
        var slotOf = slots.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.Ordinal);

        // algebraic elements in topological order; integrator outputs, references and inputs are sources
        var algebraic = patch.Elements.Where(IsAlgebraic).ToList();
        var order = new List<Element>();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var pending = new List<Element>(algebraic);
        while (pending.Count > 0)
        {
            var next = pending.FirstOrDefault(e => Dependencies(patch, e).All(placed.Contains));
            if (next is null)
                throw new PatchException("algebraic loop (feedback without an integrator) through " +
                                         string.Join(", ", InLoop(patch, pending)));
            order.Add(next);
            placed.Add(next.Name);
            pending.Remove(next);
        }

        // each integrator right after the last algebraic element its inputs need (ties: patch order)
        var position = order.Select((e, i) => (e.Name, i)).ToDictionary(x => x.Name, x => x.i, StringComparer.Ordinal);
        var integrators = patch.Elements.Where(e => e.Kind == ElementKind.Integrator).ToList();
        int After(Element integrator) =>
            Dependencies(patch, integrator).Select(n => position[n]).DefaultIfEmpty(-1).Max();
        var evaluation = new List<Element>();
        evaluation.AddRange(integrators.Where(i => After(i) == -1));
        for (int p = 0; p < order.Count; p++)
        {
            evaluation.Add(order[p]);
            evaluation.AddRange(integrators.Where(i => After(i) == p));
        }

        var terms = new List<Term>();
        var entries = new List<TableEntry>();
        var functions = new List<FunctionTable>();
        var generators = new List<GeneratorSpec>();
        Term MakeTerm(Link link)
        {
            var (source, exact, pots) = Resolve(patch, link);
            return new Term(slotOf[source], f.ToCoefficient(exact), exact, pots);
        }

        foreach (var e in evaluation)
        {
            int first = terms.Count;
            int split = 0, fn = -1;
            OpKind kind;
            switch (e.Kind)
            {
                case ElementKind.Summer:
                    kind = OpKind.Summer;
                    terms.AddRange(e.Inputs.Select(MakeTerm));
                    break;
                case ElementKind.Integrator:
                    kind = OpKind.Integrator;
                    terms.AddRange(e.InitialCondition.Select(MakeTerm));
                    split = e.InitialCondition.Count;
                    terms.AddRange(e.Inputs.Select(MakeTerm));
                    break;
                case ElementKind.Multiplier:
                    kind = OpKind.Multiplier;
                    terms.AddRange(e.Inputs.Select(MakeTerm));
                    break;
                case ElementKind.Function:
                    kind = OpKind.Function;
                    terms.Add(MakeTerm(e.Inputs[0]));
                    fn = functions.Count;
                    functions.Add(e.Function!);
                    break;
                case ElementKind.Comparator:
                    kind = OpKind.Comparator;
                    terms.AddRange(e.Inputs.Select(MakeTerm));
                    split = 2;
                    terms.AddRange(e.Control.Select(MakeTerm));
                    break;
                case ElementKind.Potentiometer:
                    kind = OpKind.Scale;
                    var t = MakeTerm(e.Inputs[0]);
                    double exact = t.Exact * e.Setting;
                    terms.Add(t with { Coefficient = f.ToCoefficient(exact), Exact = exact, Potentiometers = [.. t.Potentiometers, e.Name] });
                    break;
                case ElementKind.Generator:
                    kind = OpKind.Generator;
                    fn = generators.Count;
                    generators.Add(new GeneratorSpec(e.Waveform, e.Frequency, e.Setting,
                        (long)Math.Round(e.Frequency * f.FrameSeconds * Math.Pow(2, Formats.PhaseBits)), f.ToCoefficient(e.Setting)));
                    break;
                default:
                    throw new PatchException($"{e.Name}: {e.Kind} is not evaluated");
            }
            entries.Add(new TableEntry(e.Name, kind, slotOf[e.Name], first, terms.Count - first, split, e.TimeScale, fn));
        }

        var constants = patch.Elements
            .Where(e => e.Kind == ElementKind.Reference)
            .Select(e => (slotOf[e.Name], f.ToValue(e.Setting)))
            .ToArray();
        var inputs = patch.Elements.Where(e => e.Kind == ElementKind.Input).Select(e => e.Name).ToArray();

        // the frame's limit is its clocks, not its terms: BuildForMachine checks them (design 4.8)
        return new Table(f, [.. entries], [.. terms], [.. slots], constants, [.. functions], inputs, [.. generators]);
    }

    /// <summary>
    /// New coefficients for a table whose structure has not changed (a turned potentiometer):
    /// the engine writes them as single words, without switching tables.
    /// </summary>
    public static long[] Coefficients(Patch patch, Table table)
    {
        var fresh = Build(patch, table.Formats);
        if (fresh.Terms.Length != table.Terms.Length ||
            !fresh.Entries.Select(e => (e.Name, e.FirstTerm)).SequenceEqual(table.Entries.Select(e => (e.Name, e.FirstTerm))))
            throw new PatchException("the patch's structure changed: build and load a new table");
        return [.. fresh.Terms.Select(t => t.Coefficient)];
    }

    private static bool IsAlgebraic(Element e) => e.Kind switch
    {
        ElementKind.Summer or ElementKind.Multiplier or ElementKind.Function or ElementKind.Comparator or ElementKind.Generator => true,
        ElementKind.Potentiometer => e.Probed,
        _ => false,
    };

    /// <summary>The algebraic elements an element reads (after folding potentiometers).</summary>
    private static IEnumerable<string> Dependencies(Patch patch, Element e) =>
        e.Inputs.Concat(e.InitialCondition).Concat(e.Control)
            .Select(l => Resolve(patch, l).Source)
            .Where(s => IsAlgebraic(patch[s]))
            .Distinct();

    /// <summary>Follows a link through unprobed potentiometers to the element that has a value slot.</summary>
    private static (string Source, double Exact, string[] Pots) Resolve(Patch patch, Link link)
    {
        double c = link.Weight;
        var pots = new List<string>();
        var e = patch[link.Source];
        while (e.Kind == ElementKind.Potentiometer && !e.Probed)
        {
            if (pots.Contains(e.Name))
                throw new PatchException($"potentiometers in a ring: {string.Join(", ", pots)}");
            pots.Add(e.Name);
            c *= e.Setting;
            e = patch[e.Inputs[0].Source];
        }
        return (e.Name, c, [.. pots]);   // a probed potentiometer ends the chain: it has its own slot
    }

    private static IEnumerable<string> InLoop(Patch patch, List<Element> pending)
    {
        // elements that can reach themselves through algebraic dependencies
        var names = pending.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var e in pending)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<string>(Dependencies(patch, e).Where(names.Contains));
            while (stack.Count > 0)
            {
                var n = stack.Pop();
                if (n == e.Name)
                {
                    yield return e.Name;
                    break;
                }
                if (seen.Add(n))
                    foreach (var d in Dependencies(patch, patch[n]).Where(names.Contains))
                        stack.Push(d);
            }
        }
    }

    private static void Check(Patch patch, Formats f)
    {
        var c = patch.Capacity;
        void Count(ElementKind kind, int max, string what)
        {
            int n = patch.Elements.Count(e => e.Kind == kind);
            if (n > max)
                throw new PatchException($"{n} {what}; the machine has {max}");
        }
        Count(ElementKind.Integrator, c.Integrators, "integrators");
        Count(ElementKind.Summer, c.Summers, "summers");
        Count(ElementKind.Potentiometer, c.Potentiometers, "potentiometers");
        Count(ElementKind.Multiplier, c.Multipliers, "multipliers");
        Count(ElementKind.Function, c.Functions, "function generators");
        Count(ElementKind.Comparator, c.Comparators, "comparators");
        Count(ElementKind.Input, c.Inputs, "analog inputs");
        Count(ElementKind.Generator, c.Generators, "signal generators");

        foreach (var e in patch.Elements)
        {
            foreach (var l in e.Inputs.Concat(e.InitialCondition).Concat(e.Control))
            {
                if (!patch.Contains(l.Source))
                    throw new PatchException($"{e.Name}: no element {l.Source}");
                if (l.Weight is not (1 or 10))
                    throw new PatchException($"{e.Name}: input weight {l.Weight}; the machine has 1 and 10");
            }
            void Inputs(int min, int max)
            {
                if (e.Inputs.Count < min || e.Inputs.Count > max)
                    throw new PatchException(min == max
                        ? $"{e.Name}: {e.Kind} needs {min} input(s), has {e.Inputs.Count}"
                        : $"{e.Name}: {e.Inputs.Count} inputs; a {e.Kind} has {min} to {max}");
            }
            switch (e.Kind)
            {
                case ElementKind.Summer:
                    Inputs(1, c.InputsPerAmplifier);
                    break;
                case ElementKind.Integrator:
                    Inputs(0, c.InputsPerAmplifier);
                    if (e.InitialCondition.Count > c.InitialConditionInputs)
                        throw new PatchException($"{e.Name}: {e.InitialCondition.Count} IC inputs; an integrator has {c.InitialConditionInputs}");
                    if (!TimeScales.Contains(e.TimeScale))
                        throw new PatchException($"{e.Name}: time scale {e.TimeScale}; the machine has 1, 10, 100 and 1000");
                    break;
                case ElementKind.Potentiometer:
                    Inputs(1, 1);
                    if (e.Inputs[0].Weight != 1)
                        throw new PatchException($"{e.Name}: a potentiometer's input has no weight");
                    if (e.Setting is < 0 or > 1 || double.IsNaN(e.Setting))
                        throw new PatchException($"{e.Name}: setting {e.Setting}; a potentiometer goes from 0 to 1");
                    break;
                case ElementKind.Multiplier:
                    Inputs(2, 2);
                    break;
                case ElementKind.Function:
                    Inputs(1, 1);
                    if (e.Function is null)
                        throw new PatchException($"{e.Name}: no function table");
                    break;
                case ElementKind.Comparator:
                    Inputs(2, 2);
                    if (e.Control.Count is < 1 or > 2)
                        throw new PatchException($"{e.Name}: a comparator has 1 or 2 control inputs");
                    break;
                case ElementKind.Generator:
                    double top = BoardProfile.GeneratorLimit(f);
                    if (!(e.Frequency >= 0 && e.Frequency <= top))
                        throw new PatchException($"{e.Name}: frequency {e.Frequency} Hz; the generator goes from 0 to {top / 1000:0.#} kHz at the {f.FrameSeconds * 1e6:0} µs frame");
                    if (e.Setting is < 0 or > 1 || double.IsNaN(e.Setting))
                        throw new PatchException($"{e.Name}: amplitude {e.Setting}; it goes from 0 to 1");
                    break;
                case ElementKind.Reference:
                    if (e.Setting is not (1.0 or -1.0))
                        throw new PatchException($"{e.Name}: a reference is +1 or -1");
                    break;
            }
        }
    }
}
