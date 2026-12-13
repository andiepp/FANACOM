using System.Collections.Concurrent;
using System.Diagnostics;
using AnalogComputer.Engine;
using H = AnalogComputer.Engine.HardwareImage;

namespace AnalogComputer.Panel;

/// <summary>
/// The board as the IDE's machine (design 5, phase 4): the FPGA engine on the Arty Z7-20, reached over
/// the ARM program's serial protocol. The engine runs in real time from its own clock (1 µs or 2 µs
/// frames); the PC only sends changes and reads the display about 20 times a second, in one command.
/// The scope's sweeps come from the engine's capture unit, sample for sample what the engine computed.
/// </summary>
public sealed class Board : IMachine
{
    private const int SweepPoints = 2000;
    private const int PersistentSweeps = 6;
    private const double PollSeconds = 0.05;

    private readonly BoardLink link;
    private readonly ConcurrentQueue<Action> commands = new();
    private readonly Thread thread;
    private volatile bool running = true;
    private volatile Snapshot? latest;

    // owned by the board thread
    private Table? boardTable;           // the table the engine runs
    private int bank;
    private readonly int[] channelSlot = [-1, -1, -1, -1];
    private string?[] channels = new string?[4];
    private RunMode runMode = RunMode.Manual;
    private RunSettings run = new();
    private double window;
    private double opSeconds = 1;
    private bool haltOnOverload;
    private Mode requested = Mode.IC;    // the mode last set by hand
    private RunResult? lastRun;
    private readonly LinkedList<Sweep> finished = new();

    // the capture as armed
    private Sweep? capture;
    private int capMode;
    private long capDecimation = 1;
    private int capLength;
    private long capTimeout;
    private int capHave;
    private TriggerSource trigger = TriggerSource.RunStart;

    public Board(BoardLink link, string port)
    {
        this.link = link;
        Port = port;
        Name = $"BOARD · {port}";
        thread = new Thread(Loop) { IsBackground = true, Name = "BOARD" };
        thread.Start();
    }

    /// <summary>Opens the serial port, checks the board and resets its engine.</summary>
    public static Board Open(string port)
    {
        var sp = new System.IO.Ports.SerialPort(port, BoardLink.Baud) { ReadTimeout = 2000, WriteTimeout = 2000, ReadBufferSize = 1 << 17 };
        sp.Open();
        sp.DiscardInBuffer();
        var link = new BoardLink(sp.BaseStream);
        try
        {
            link.Connect();
            link.ResetEngine();
        }
        catch
        {
            link.Dispose();
            throw;
        }
        return new Board(link, port);
    }

    public string Name { get; }

    /// <summary>The serial port the board is on.</summary>
    public string Port { get; }
    public BoardInfo? Info => link.Info;
    public Snapshot? Latest => latest;
    public string? Error { get; private set; }
    public Table? Table { get; private set; }
    public string? Fault { get; private set; }

    /// <summary>The connection broke (the board stopped answering); the IDE should go back to SIM.</summary>
    public bool Lost { get; private set; }

    private double Rate => boardTable?.Formats.FrameRate ?? 1e6;
    private double SweepLength => window > 0 ? window : opSeconds;

    public void Apply(PanelDocument doc)
    {
        var (table, error) = PanelCompiler.Build(doc);
        Error = error;
        var channelNames = (string?[])doc.Scope.Channels.Clone();
        double newWindow = doc.Scope.Window;
        double newOp = doc.Run.OpSeconds;
        var inputs = doc.Elements.Where(e => e.Kind == ElementKind.Input).Select(e => (e.Name, e.Setting)).ToArray();
        bool halt = doc.Run.HaltOnOverload;
        if (table is null)
        {
            commands.Enqueue(() => haltOnOverload = halt);
            return;
        }
        var old = Table;
        Table = table;
        commands.Enqueue(() =>
        {
            haltOnOverload = halt;
            var writes = new List<HardwareWrite>();
            bool newFrame = boardTable is not null && boardTable.Formats.FrameSeconds != table.Formats.FrameSeconds;
            if (boardTable is null)
            {
                bank = 0;
                writes.AddRange(H.Load(table, 0));
                writes.AddRange(H.InitialValues(table));
                writes.Add(new(H.ClearStates, 0xFFFFF));
                writes.Add(new(H.Bank, 0));
                writes.Add(new(H.Period, (ulong)H.PeriodClocks(table)));
                writes.Add(new(H.Mode, (ulong)Mode.IC));
            }
            else if (old is not null && Simulator.SameStructure(old, table) && Simulator.SameStructure(boardTable, table))
            {
                writes.AddRange(H.Coefficients(table, [.. table.Terms.Select(t => t.Coefficient)], bank));
            }
            else
            {
                // the new table into the other bank, then the switch at a frame boundary
                link.WriteAll(H.Load(table, 1 - bank));
                bank = 1 - bank;
                writes.AddRange(H.InitialValues(table));
                if (newFrame)
                    writes.Add(new(H.Period, (ulong)H.PeriodClocks(table)));
                writes.Add(new(H.Bank, (ulong)bank));
            }
            foreach (var (name, value) in inputs)
                if (table.HasSlot(name))
                {
                    long v = Math.Clamp(table.Formats.ToValue(value), -table.Formats.Limit, table.Formats.Limit);
                    writes.Add(new(H.Value + table.SlotOf(name), (ulong)v & 0xFFFF_FFFF));
                }
            link.WriteAll(writes);
            boardTable = table;
            for (int ch = 0; ch < 4; ch++)
                channelSlot[ch] = channelNames[ch] is { } n && table.HasSlot(n) ? table.SlotOf(n) : -1;
            if (newFrame && runMode != RunMode.Manual)
                StartSequence(runMode, run);       // the frame counts follow the new frame
            bool scope = !channelNames.SequenceEqual(channels) || newWindow != window || (newWindow <= 0 && newOp != opSeconds);
            channels = channelNames;
            window = newWindow;
            opSeconds = newOp;
            if (scope || newFrame || capture is null)
            {
                finished.Clear();
                Arm(runMode != RunMode.Manual || requested != Mode.OP ? CaptureModel.AtRunStart : ChannelATrigger);
            }
        });
    }

    public void IC() => Manual(Mode.IC);
    public void OP() => Manual(Mode.OP);
    public void Hold() => Manual(Mode.HOLD);

    private void Manual(Mode m) =>
        commands.Enqueue(() =>
        {
            if (boardTable is null)
                return;
            bool wasSequence = runMode != RunMode.Manual;
            runMode = RunMode.Manual;
            var previous = requested;
            requested = m;
            if (wasSequence)
                finished.Clear();
            // OP from IC starts a run: the sweep starts with it; OP from HOLD goes on with channel A.
            // The capture is armed before the mode changes, or it would miss the run's first frame.
            if (m == Mode.IC || (m == Mode.OP && previous == Mode.IC) || wasSequence)
                Arm(m == Mode.OP && previous != Mode.IC ? ChannelATrigger : CaptureModel.AtRunStart);
            link.WriteOne(H.Mode, (ulong)m);
        });

    public void Repetitive(RunSettings settings) => Sequence(RunMode.Repetitive, settings);
    public void Single(RunSettings settings) => Sequence(RunMode.Single, settings);

    private void Sequence(RunMode mode, RunSettings settings)
    {
        var s = new RunSettings { IcSeconds = settings.IcSeconds, OpSeconds = settings.OpSeconds, Mode = mode, HaltOnOverload = settings.HaltOnOverload };
        commands.Enqueue(() =>
        {
            if (boardTable is null)
                return;
            run = s;
            opSeconds = s.OpSeconds;
            runMode = mode;
            finished.Clear();
            Arm(CaptureModel.AtRunStart);
            StartSequence(mode, s);
        });
    }

    private void StartSequence(RunMode mode, RunSettings s)
    {
        long ic = Math.Max(1, (long)Math.Round(s.IcSeconds * Rate));
        long op = Math.Max(1, (long)Math.Round(s.OpSeconds * Rate));
        link.WriteAll([new(H.IcFrames, (ulong)ic), new(H.OpFrames, (ulong)op), new(H.Start, mode == RunMode.Repetitive ? 1UL : 2UL)]);
    }

    /// <summary>Sets the capture up for the scope's channels and time base and arms it.</summary>
    private void Arm(int mode)
    {
        long sweepFrames = Math.Max(2, (long)Math.Round(SweepLength * Rate));
        capDecimation = Math.Max(1, (sweepFrames + SweepPoints - 1) / SweepPoints);
        // samples at the sweep's frames 1, 1 + decimation, ... up to its last frame (not into the next run)
        capLength = (int)Math.Min(H.CaptureSamples, (sweepFrames - 1) / capDecimation + 1);
        capTimeout = mode == CaptureModel.OnRisingA ? sweepFrames : 0;     // as the scope's AUTO trigger
        capMode = mode;
        capHave = 0;
        capture = new Sweep((string?[])channels.Clone(), capLength, capDecimation / Rate, SweepLength);
        long slots = 0;
        for (int ch = 0; ch < 4; ch++)
            slots |= (long)Math.Max(0, channelSlot[ch]) << (8 * ch);
        link.WriteAll([
            new(H.CaptureSlots, (ulong)slots),
            new(H.CaptureDecimation, (ulong)capDecimation),
            new(H.CaptureLength, (ulong)capLength),
            new(H.CaptureTimeout, (ulong)capTimeout),
            new(H.CaptureArm, (ulong)mode)]);
    }

    private void Loop()
    {
        var clock = Stopwatch.StartNew();
        double lastPoll = -1, speedStart = 0, speed = 1;
        long speedFrames = -1, lastRunFrames = 0;
        double[]? lastPeak = null;
        bool[]? lastOverload = null;
        while (running)
        {
            try
            {
                while (commands.TryDequeue(out var c))
                    c();
                double t = clock.Elapsed.TotalSeconds;
                if (boardTable is null || t - lastPoll < PollSeconds)
                {
                    Thread.Sleep(5);
                    continue;
                }
                lastPoll = t;
                var p = Poll();
                if (speedFrames < 0 || t - speedStart >= 1)
                {
                    if (speedFrames >= 0)
                        speed = (p.Frames - speedFrames) / ((t - speedStart) * Rate);
                    speedFrames = p.Frames;
                    speedStart = t;
                }
                if (runMode == RunMode.Repetitive && p.RunFrames < lastRunFrames && lastPeak is not null)
                    lastRun = new RunResult(boardTable, lastPeak, lastOverload!);    // a new run: the last poll had the old one's peaks
                lastRunFrames = p.RunFrames;
                lastPeak = p.Peak;
                lastOverload = p.Overload;
                if (haltOnOverload && p.AnyOverload && p.Mode == Mode.OP)
                {
                    link.WriteOne(H.Mode, (ulong)Mode.HOLD);
                    runMode = RunMode.Manual;
                    requested = Mode.HOLD;
                }
                Publish(p, speed);
            }
            catch (Exception ex) when (ex is BoardException or IOException or TimeoutException or InvalidOperationException or UnauthorizedAccessException)
            {
                Fault = ex.Message;
                Lost = true;
                running = false;
            }
        }
    }

    private sealed record PollResult(Mode Mode, bool AnyOverload, long Frames, long RunFrames, double[] Values, double[] Peak, bool[] Overload);

    /// <summary>One read of everything the display shows, and the capture's new samples.</summary>
    private PollResult Poll()
    {
        var t = boardTable!;
        int n = t.SlotNames.Length;
        var ranges = new List<(int, int)>
        {
            (H.ReadStatus, 3),               // status, frames, run frames
            (H.ReadCaptureStatus, 2),        // capture status, trigger
            (H.ReadValue, n),
            (H.ReadPeak, n),
            (H.ReadOverload, (n + 31) / 32),
        };
        var w = link.ReadRanges(ranges);
        uint capStatus = w[3];
        int count = (int)(capStatus & 0x1FFF);
        int state = (int)((capStatus >> 16) & 3);
        if (capture is not null && count > capHave)
        {
            // the new samples, as many as one answer takes
            int take = Math.Min(count - capHave, (link.MaxWords - 4) / 4);
            var cr = new List<(int, int)>();
            for (int ch = 0; ch < 4; ch++)
                cr.Add((H.ReadCapture + ch * 0x1000 + capHave, take));
            var s = link.ReadRanges(cr);
            double one = t.Formats.One;
            for (int i = 0; i < take; i++)
                capture.Add(Sample(0, s[i]), Sample(1, s[take + i]), Sample(2, s[2 * take + i]), Sample(3, s[3 * take + i]));
            capHave += take;
            double Sample(int ch, uint raw) => channelSlot[ch] >= 0 ? (int)raw / one : double.NaN;
            if (capHave == take)       // the sweep's first samples: what started it
                trigger = capMode switch
                {
                    CaptureModel.AtRunStart => TriggerSource.RunStart,
                    CaptureModel.OnRisingA when (capStatus & (1u << 18)) == 0 => TriggerSource.ChannelA,
                    _ => TriggerSource.Free,
                };
        }
        // a run start that already went by (manual OP): channel A from now on
        if (state == CaptureModel.Armed && capMode == CaptureModel.AtRunStart && runMode == RunMode.Manual
            && requested == Mode.OP && (Mode)(w[0] & 3) == Mode.OP && w[2] > 1)
            Arm(ChannelATrigger);
        if (state == CaptureModel.Done && capture is not null && capHave >= count)
        {
            Finish();
            // the next sweep: in REP and Single the next run, in manual OP channel A (or free running)
            Arm(runMode == RunMode.Manual && requested == Mode.OP ? ChannelATrigger : CaptureModel.AtRunStart);
        }

        var f = t.Formats;
        var values = new double[n];
        var peak = new double[n];
        var overload = new bool[n];
        for (int i = 0; i < n; i++)
        {
            values[i] = f.ToMachineUnits((int)w[5 + i]);
            peak[i] = f.ToMachineUnits((int)w[5 + n + i]);
            overload[i] = ((w[5 + 2 * n + i / 32] >> (i % 32)) & 1) != 0;
        }
        uint status = w[0];
        return new PollResult((Mode)(status & 3), (status & 4) != 0, w[1], w[2], values, peak, overload);
    }

    /// <summary>Manual OP after the first sweep: channel A rising through zero, free running when A is off.</summary>
    private int ChannelATrigger => channelSlot[0] >= 0 ? CaptureModel.OnRisingA : CaptureModel.AtNextFrame;

    private void Finish()
    {
        if (capture is null || capture.Count < 2)
            return;
        finished.AddFirst(capture);
        while (finished.Count > PersistentSweeps)
            finished.RemoveLast();
        capture = null;
    }

    private void Publish(PollResult p, double speed)
    {
        var t = boardTable!;
        latest = new Snapshot
        {
            Table = t,
            Values = p.Values,
            Overload = p.Overload,
            Peak = p.Peak,
            Mode = p.Mode,
            RunMode = runMode,
            RunTime = p.RunFrames * t.Formats.FrameSeconds,
            Frames = p.Frames,
            Speed = speed,
            Current = capture?.Copy(),
            Finished = [.. finished],
            SweepLength = SweepLength,
            Trigger = trigger,
            LastRun = lastRun is not null && lastRun.Table == t && runMode == RunMode.Repetitive ? lastRun : null,
        };
    }

    public void Dispose()
    {
        running = false;
        thread.Join(1000);
        link.Dispose();
    }
}
