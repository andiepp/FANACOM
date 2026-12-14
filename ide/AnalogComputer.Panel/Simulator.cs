using System.Collections.Concurrent;
using System.Diagnostics;
using AnalogComputer.Engine;

namespace AnalogComputer.Panel;

using Engine = AnalogComputer.Engine.Engine;

/// <summary>One sweep of the scope: up to four channels, sampled every <see cref="Dt"/> seconds from the run's start.</summary>
public sealed class Sweep
{
    public Sweep(string?[] channels, int capacity, double dt, double length)
    {
        Channels = channels;
        Dt = dt;
        Length = length;
        Samples = [.. Enumerable.Range(0, 4).Select(_ => new double[capacity])];
    }

    public string?[] Channels { get; }
    public double[][] Samples { get; }
    public double Dt { get; }

    /// <summary>The sweep's full length in seconds (the scope's time axis).</summary>
    public double Length { get; }

    public int Count { get; private set; }

    public bool Full => Count == Samples[0].Length;

    internal void Add(double a, double b, double c, double d)
    {
        if (Full)
            return;
        Samples[0][Count] = a;
        Samples[1][Count] = b;
        Samples[2][Count] = c;
        Samples[3][Count] = d;
        Count++;
    }

    internal Sweep Copy()
    {
        var s = new Sweep(Channels, Samples[0].Length, Dt, Length) { Count = Count };
        for (int ch = 0; ch < 4; ch++)
            Array.Copy(Samples[ch], s.Samples[ch], Count);
        return s;
    }
}

/// <summary>
/// What starts a sweep: the start of a run (every run, and the first sweep of a manual OP); in
/// manual OP afterwards channel A rising through zero, or the free-running sweep when A is off or
/// crosses no zero within one sweep length (as an oscilloscope's AUTO trigger).
/// </summary>
public enum TriggerSource { RunStart, ChannelA, Free }

/// <summary>The peaks and overload lamps a run ended with (the scaling help in REP).</summary>
public sealed record RunResult(Table Table, double[] Peak, bool[] Overload)
{
    public bool Has(string name) => Table.HasSlot(name);
    public double PeakOf(string name) => Peak[Table.SlotOf(name)];
    public bool Overloaded(string name) => Table.HasSlot(name) && Overload[Table.SlotOf(name)];
}

/// <summary>What the display shows: a consistent picture of the machine, published about 30 times a second.</summary>
public sealed class Snapshot
{
    public required Table Table { get; init; }
    public required double[] Values { get; init; }
    public required bool[] Overload { get; init; }
    public required double[] Peak { get; init; }
    public required Mode Mode { get; init; }
    public required RunMode RunMode { get; init; }
    public required double RunTime { get; init; }
    public required long Frames { get; init; }

    /// <summary>Simulated time per wall-clock time over the last second (1 = real time).</summary>
    public required double Speed { get; init; }

    /// <summary>The sweep being drawn now, and the last finished ones (newest first) for the persistent screen.</summary>
    public required Sweep? Current { get; init; }
    public required IReadOnlyList<Sweep> Finished { get; init; }

    /// <summary>The scope's time base: the sweep length in seconds (the screen's full width).</summary>
    public required double SweepLength { get; init; }

    /// <summary>What starts a sweep now.</summary>
    public required TriggerSource Trigger { get; init; }

    /// <summary>Peaks and overload lamps of the last complete run in REP (null: none yet, or the table has changed since).</summary>
    public RunResult? LastRun { get; init; }

    public bool Has(string name) => Table.HasSlot(name);
    public double Value(string name) => Values[Table.SlotOf(name)];
    public bool Overloaded(string name) => Table.HasSlot(name) && Overload[Table.SlotOf(name)];
    public double PeakOf(string name) => Peak[Table.SlotOf(name)];
}

/// <summary>
/// The offline machine (design 6.6): the bit-exact engine on a thread of its own, paced to real time
/// (1 MHz, or 500 kHz for a patch on the 2 µs frame), with the scope's capture. The IDE sends it changes; it never waits for the display.
/// </summary>
public sealed class Simulator : IMachine
{
    private const int SweepPoints = 2000;
    private const int PersistentSweeps = 6;
    private const long MaxBatch = 50_000;     // at most 50 ms of machine time per round, so commands stay quick

    private readonly ConcurrentQueue<Action> commands = new();
    private readonly Thread thread;
    private volatile bool running = true;
    private volatile Snapshot? latest;

    // owned by the simulation thread
    private Engine? engine;
    private Table? builtTable;           // the newest table sent to the engine (UI thread)
    private readonly int[] channelSlot = [-1, -1, -1, -1];
    private string?[] channels = new string?[4];
    private Table? channelTable;
    private RunMode runMode = RunMode.Manual;
    private RunSettings run = new();
    private double window;              // 0: the sweep is the OP time
    private double opSeconds = 1;
    private Sweep? current;
    private readonly LinkedList<Sweep> finished = new();
    private long decimation = 1;
    private long sweepFrames;
    private long sweepStart;
    private Mode lastMode = Mode.IC;
    private bool haltOnOverload;
    private bool armed;                 // manual OP: the sweep is over, the next one waits for the trigger
    private bool waitRun;               // REP and Single: the sweep is over, the next one waits for the next run
    private long armedAt;
    private double lastA = double.NaN;
    private TriggerSource trigger = TriggerSource.RunStart;
    private RunResult? lastRun;

    /// <summary>Frames a second of the machine as loaded: 1 MHz or 500 kHz (design D8).</summary>
    private double Rate => engine?.Table.Formats.FrameRate ?? 1e6;

    public Simulator()
    {
        thread = new Thread(Loop) { IsBackground = true, Name = "SIM", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    public string Name => "SIM";

    public Snapshot? Latest => latest;

    /// <summary>Why the panel cannot run now (null: it runs). The machine keeps the last patch that worked.</summary>
    public string? Error { get; private set; }

    public Table? Table => builtTable;

    /// <summary>The last command the simulation thread could not carry out (null: none).</summary>
    public string? Fault { get; private set; }

    /// <summary>Takes the panel as it is now: a new table, or only new coefficients if the structure is the same.</summary>
    public void Apply(PanelDocument doc)
    {
        var (table, error) = PanelCompiler.Build(doc);
        Error = error;
        var channelNames = (string?[])doc.Scope.Channels.Clone();
        double newWindow = doc.Scope.Window;
        double newOp = doc.Run.OpSeconds;
        var inputs = doc.Elements.Where(e => e.Kind is ElementKind.Input or ElementKind.Accel).Select(e => (e.Name, e.Setting)).Concat(BoardSupport.KeyValues(doc)).ToArray();
        bool halt = doc.Run.HaltOnOverload;
        if (table is null)
        {
            commands.Enqueue(() => { haltOnOverload = halt; });
            return;
        }
        var old = builtTable;
        builtTable = table;
        commands.Enqueue(() =>
        {
            haltOnOverload = halt;
            if (engine is null)
            {
                engine = new Engine(table, Integration.SemiImplicit);
                engine.SetMode(Mode.IC);
            }
            else if (old is not null && SameStructure(old, table) && !engine.LoadPending && SameStructure(engine.Table, table))
            {
                engine.SetCoefficients([.. table.Terms.Select(t => t.Coefficient)]);
            }
            else
            {
                engine.Load(table);
            }
            if (old is not null && old.Formats.FrameSeconds != table.Formats.FrameSeconds)
                frameChanged = true;   // the sweep restarts when the new frame is in
            foreach (var (name, value) in inputs)
                pendingInputs[name] = value;
            if (!channelNames.SequenceEqual(channels) || newWindow != window || (newWindow <= 0 && newOp != opSeconds))
            {
                channels = channelNames;
                window = newWindow;
                opSeconds = newOp;
                channelTable = null;
                RestartSweep(keepFinished: false);
            }
        });
    }

    private readonly Dictionary<string, double> pendingInputs = new(StringComparer.Ordinal);
    private bool frameChanged;
    private double sweepRate = 1e6;

    /// <summary>Same elements, slots, order and time scales: only coefficients differ (a turned potentiometer).</summary>
    public static bool SameStructure(Table a, Table b) =>
        a.Entries.SequenceEqual(b.Entries)
        && a.Terms.Length == b.Terms.Length
        && a.Terms.Select(t => t.Slot).SequenceEqual(b.Terms.Select(t => t.Slot))
        && a.SlotNames.SequenceEqual(b.SlotNames)
        && a.Constants.SequenceEqual(b.Constants)
        && a.Functions.Select(f => f.Name).SequenceEqual(b.Functions.Select(f => f.Name))
        && a.Generators.SequenceEqual(b.Generators);

    public void IC() => Command(RunMode.Manual, e => e.SetMode(Mode.IC));
    public void OP() => Command(RunMode.Manual, e => e.SetMode(Mode.OP));
    public void Hold() => Command(RunMode.Manual, e => e.SetMode(Mode.HOLD));

    public void Repetitive(RunSettings settings) => Sequence(RunMode.Repetitive, settings);
    public void Single(RunSettings settings) => Sequence(RunMode.Single, settings);

    private void Sequence(RunMode mode, RunSettings settings)
    {
        var s = new RunSettings { IcSeconds = settings.IcSeconds, OpSeconds = settings.OpSeconds, Mode = mode, HaltOnOverload = settings.HaltOnOverload };
        commands.Enqueue(() =>
        {
            if (engine is null)
                return;
            run = s;
            opSeconds = s.OpSeconds;
            runMode = mode;
            long ic = Math.Max(1, (long)Math.Round(s.IcSeconds * Rate));
            long op = Math.Max(1, (long)Math.Round(s.OpSeconds * Rate));
            if (mode == RunMode.Repetitive)
                engine.StartRepetitive(ic, op);
            else
                engine.StartSingle(ic, op);
            RestartSweep(keepFinished: false);
        });
    }

    private void Command(RunMode mode, Action<Engine> action) =>
        commands.Enqueue(() =>
        {
            if (engine is null)
                return;
            bool wasSequence = runMode != RunMode.Manual;
            runMode = mode;
            action(engine);
            if (wasSequence)
                RestartSweep(keepFinished: false);
        });

    /// <summary>Runs the machine for the given machine time at once, without pacing (tests, rendering).</summary>
    public void RunFor(double seconds)
    {
        using var done = new ManualResetEventSlim();
        commands.Enqueue(() =>
        {
            long n = (long)Math.Round(seconds * Rate);
            for (long i = 0; i < n && engine is not null; i++)
                Frame();
            Publish(1);
            done.Set();
        });
        done.Wait();
    }

    /// <summary>Waits until every command sent so far has been carried out.</summary>
    public void Sync()
    {
        using var done = new ManualResetEventSlim();
        commands.Enqueue(() => { Publish(1); done.Set(); });
        done.Wait();
    }

    /// <summary>Pauses real-time pacing (for tests and rendering, which drive the machine with RunFor).</summary>
    public bool Paced { get; set; } = true;

    private void Loop()
    {
        var clock = Stopwatch.StartNew();
        double clockFrames = 0, lastPublish = 0, speedFrames = 0, speedStart = 0, speed = 1;
        double rate = 1e6;
        while (running)
        {
            while (commands.TryDequeue(out var c))
            {
                try
                {
                    c();
                }
                catch (Exception ex)
                {
                    // the machine keeps running the last good table; the IDE shows the reason
                    Fault = ex.Message;
                }
            }
            if (engine is null || !Paced)
            {
                Thread.Sleep(5);
                clockFrames = clock.Elapsed.TotalSeconds * Rate;
                continue;
            }
            if (Rate != rate)
            {
                rate = Rate;    // another frame: pacing starts again from now
                clockFrames = clock.Elapsed.TotalSeconds * rate;
                speedFrames = 0;
                speedStart = clock.Elapsed.TotalSeconds;
            }
            double now = clock.Elapsed.TotalSeconds * rate;
            long due = (long)(now - clockFrames);
            if (due <= 0)
            {
                Thread.Sleep(1);
                continue;
            }
            if (due > MaxBatch)
            {
                due = MaxBatch;
                clockFrames = now - MaxBatch;  // the PC cannot keep up: machine time falls behind
            }
            for (long i = 0; i < due; i++)
                Frame();
            clockFrames += due;
            speedFrames += due;

            double t = clock.Elapsed.TotalSeconds;
            if (t - speedStart >= 1)
            {
                speed = speedFrames / ((t - speedStart) * rate);
                speedFrames = 0;
                speedStart = t;
            }
            if (t - lastPublish >= 0.03)
            {
                Publish(speed);
                lastPublish = t;
            }
        }
    }

    private void Frame()
    {
        var e = engine!;
        if (pendingInputs.Count > 0)
        {
            foreach (var (name, value) in pendingInputs.ToArray())
                if (e.Table.HasSlot(name))
                {
                    e.SetInput(name, value);
                    pendingInputs.Remove(name);
                }
        }
        e.Step();
        if (channelTable != e.Table)
            ResolveChannels(e.Table);
        if (frameChanged && sweepRate != Rate)
        {
            // the new table runs on the other frame: the sequencer's frame counts and the sweep follow it
            frameChanged = false;
            if (runMode != RunMode.Manual)
            {
                long ic = Math.Max(1, (long)Math.Round(run.IcSeconds * Rate));
                long op = Math.Max(1, (long)Math.Round(run.OpSeconds * Rate));
                if (runMode == RunMode.Repetitive)
                    e.StartRepetitive(ic, op);
                else
                    e.StartSingle(ic, op);
            }
            RestartSweep(keepFinished: false);
        }

        var mode = e.Mode;
        if (mode == Mode.OP)
        {
            double a = channelSlot[0] >= 0 ? e.ReadSlot(channelSlot[0]) : double.NaN;
            if (lastMode == Mode.IC || (current is null && !armed && !waitRun))
            {
                RestartSweep(keepFinished: true);      // a run starts: the sweep starts with it
                trigger = TriggerSource.RunStart;
            }
            else if (armed && Triggered(e, a))
            {
                RestartSweep(keepFinished: true);
            }
            lastA = a;
            if (current is not null)
            {
                long inSweep = e.RunFrames - sweepStart;
                if (inSweep > sweepFrames)
                {
                    // the sweep is over: in manual OP the next one waits for the trigger, in REP and
                    // Single for the next run
                    Finish();
                    armed = runMode == RunMode.Manual;
                    waitRun = !armed;
                    armedAt = e.RunFrames;
                }
                else if ((inSweep - 1) % decimation == 0)
                {
                    Sample(e);
                }
            }
            if (haltOnOverload && e.AnyOverload)
            {
                e.SetMode(Mode.HOLD);
                runMode = RunMode.Manual;
            }
        }
        else if (lastMode == Mode.OP && mode == Mode.IC)
        {
            Finish();   // the run is over (repetitive operation)
            armed = false;
            // its peaks stay until the next run ends (the engine clears them when OP starts)
            int n = e.Table.SlotNames.Length;
            var values = new double[n];
            var overload = new bool[n];
            var peak = new double[n];
            e.CopyState(values, overload, peak);
            lastRun = new RunResult(e.Table, peak, overload);
        }
        lastMode = mode;
    }

    /// <summary>Manual OP: channel A rising through zero; free-running when A is off or quiet for a whole sweep.</summary>
    private bool Triggered(Engine e, double a)
    {
        if (channelSlot[0] < 0)
        {
            trigger = TriggerSource.Free;
            return true;
        }
        if (lastA < 0 && a >= 0)
        {
            trigger = TriggerSource.ChannelA;
            return true;
        }
        if (e.RunFrames - armedAt >= sweepFrames)
        {
            trigger = TriggerSource.Free;
            return true;
        }
        return false;
    }

    private void Sample(Engine e) => current!.Add(Read(e, 0), Read(e, 1), Read(e, 2), Read(e, 3));

    private double Read(Engine e, int ch) => channelSlot[ch] >= 0 ? e.ReadSlot(channelSlot[ch]) : double.NaN;

    private void ResolveChannels(Table t)
    {
        for (int ch = 0; ch < 4; ch++)
            channelSlot[ch] = channels[ch] is { } n && t.HasSlot(n) ? t.SlotOf(n) : -1;
        channelTable = t;
    }

    private void RestartSweep(bool keepFinished)
    {
        if (keepFinished)
            Finish();
        else
            finished.Clear();
        armed = false;
        waitRun = false;
        double length = SweepLength;
        sweepRate = Rate;
        sweepFrames = Math.Max(2, (long)Math.Round(length * sweepRate));
        decimation = Math.Max(1, sweepFrames / SweepPoints);
        sweepStart = engine?.RunFrames - 1 ?? 0;
        if (sweepStart < 0)
            sweepStart = 0;
        current = new Sweep((string?[])channels.Clone(), (int)(sweepFrames / decimation) + 2, decimation / sweepRate, length);
    }

    /// <summary>The time base: the window, or the OP time when the window is 0 ("= OP time").</summary>
    private double SweepLength => window > 0 ? window : opSeconds;

    private void Finish()
    {
        if (current is null || current.Count < 2)
            return;
        finished.AddFirst(current);
        while (finished.Count > PersistentSweeps)
            finished.RemoveLast();
        current = null;
    }

    private void Publish(double speed)
    {
        var e = engine;
        if (e is null)
            return;
        int n = e.Table.SlotNames.Length;
        var values = new double[n];
        var overload = new bool[n];
        var peak = new double[n];
        e.CopyState(values, overload, peak);
        latest = new Snapshot
        {
            Table = e.Table,
            Values = values,
            Overload = overload,
            Peak = peak,
            Mode = e.Mode,
            RunMode = runMode,
            RunTime = e.RunTime,
            Frames = e.Frames,
            Speed = speed,
            Current = current?.Copy(),
            Finished = [.. finished],
            SweepLength = SweepLength,
            Trigger = trigger,
            LastRun = lastRun is not null && lastRun.Table == e.Table && runMode == RunMode.Repetitive ? lastRun : null,
        };
    }

    public void Dispose()
    {
        running = false;
        thread.Join(1000);
    }
}
