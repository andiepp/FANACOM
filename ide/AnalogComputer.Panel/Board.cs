using System.Collections.Concurrent;
using System.Diagnostics;
using AnalogComputer.Engine;
using H = AnalogComputer.Engine.HardwareImage;

namespace AnalogComputer.Panel;

/// <summary>
/// The board as the IDE's machine (design 5, phase 4): the FPGA engine on the Arty Z7-20, reached over
/// the ARM program's serial protocol, or the serial engine on the MAX1000 (design 4.12), whose logic
/// speaks the same protocol. The engine runs in real time from its own clock (frames of 1 or 2 µs on the
/// Arty, 2, 5 or 10 µs on the MAX1000); the PC only sends changes and reads the display about 20 times a
/// second, in one command. The board's profile (from its hello) sets the image, the outside world's
/// registers and the capture.
/// The scope's sweeps come from the engine's capture unit, sample for sample what the engine computed;
/// in manual OP with sweeps of 50 ms or more from the stream (design 4.11), without gaps, built on the
/// PC as SIM builds them.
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
    private readonly BoardProfile profile;
    private int zeroSlot;
    private int accelCode = -1;                 // the accelerometer's full scale as last written (-1: not yet)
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

    // the stream (manual OP): the sweep being built is in capture as well
    private bool streaming;
    private int streamPerSweep;
    private bool streamRunStart, streamArmed;
    private long streamIndex, streamArmedAt;
    private double streamLastA = double.NaN;

    public Board(BoardLink link, string port)
    {
        this.link = link;
        Port = port;
        profile = link.Info?.Profile ?? BoardProfile.ArtyZ7;
        zeroSlot = profile.ZeroSlot;
        Name = profile.Engine == EngineKind.Serial ? $"BOARD MAX1000 · {port}" : $"BOARD · {port}";
        thread = new Thread(Loop) { IsBackground = true, Name = "BOARD" };
        thread.Start();
    }

    /// <summary>Opens the serial port, checks the board and resets its engine.</summary>
    public static Board Open(string port)
    {
        var link = Connect(port);
        try
        {
            link.ResetEngine();
        }
        catch
        {
            link.Dispose();
            throw;
        }
        return new Board(link, port);
    }

    /// <summary>
    /// Opens the serial port at the firmware's speed and says hello: 4 Mbaud (firmware 1.1), else
    /// 921,600 baud (firmware 1.0).
    /// </summary>
    public static BoardLink Connect(string port, int timeout = 2000)
    {
        Exception? last = null;
        foreach (int baud in new[] { BoardLink.Baud, BoardLink.LegacyBaud })
        {
            var sp = new System.IO.Ports.SerialPort(port, baud) { ReadTimeout = 600, WriteTimeout = timeout, ReadBufferSize = 1 << 20 };
            sp.Open();
            Thread.Sleep(60);              // the board drops a message it got half of after 50 ms
            sp.DiscardInBuffer();
            var link = new BoardLink(sp.BaseStream);
            try
            {
                link.Connect();
                sp.ReadTimeout = timeout;
                return link;
            }
            catch (Exception ex) when (ex is TimeoutException or BoardException or IOException)
            {
                last = ex;
                link.Dispose();
            }
        }
        throw last ?? new BoardException("no answer");
    }

    public string Name { get; }

    /// <summary>The serial port the board is on.</summary>
    public string Port { get; }
    public BoardInfo? Info => link.Info;

    /// <summary>The board's profile (design 4.12): the Arty Z7-20 or the MAX1000.</summary>
    public BoardProfile Profile => profile;

    /// <summary>Reads engine or outside-world registers (low words) on the board's thread, between polls.</summary>
    public Task<uint[]> ReadAsync(int address, int count)
    {
        var done = new TaskCompletionSource<uint[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        commands.Enqueue(() =>
        {
            try { done.SetResult(link.ReadBlock(address, count)); }
            catch (Exception ex) { done.SetException(ex); }
        });
        return done.Task;
    }

    /// <summary>Runs a board command on the board's thread, between polls; a failure goes to the task, not the connection.</summary>
    private Task<T> OnBoard<T>(Func<T> f)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        commands.Enqueue(() =>
        {
            try { done.SetResult(f()); }
            catch (Exception ex) { done.SetException(ex); }
        });
        return done.Task;
    }

    /// <summary>
    /// Stores the patch as the board's startup patch (design 4.11), running as the board runs it now: REP or
    /// a single run with their times, or the mode set by hand. Returns what it will do at power-up.
    /// </summary>
    public Task<string> StoreStartupPatchAsync(PanelDocument doc) => OnBoard(() =>
    {
        if (link.Info is not { CanStorePatch: true })
            throw new BoardException("the board's firmware keeps no startup patch (firmware 1.1 does)");
        var (writes, error) = StartupPatch.Build(doc, runMode, run, requested, BoardSupport);
        if (writes is null)
            throw new BoardException(error ?? "the patch does not build");
        link.StoreStartupPatch(writes);
        return StartupPatch.Describe(runMode, run, requested);
    });

    public Task<bool> ClearStartupPatchAsync() => OnBoard(() =>
    {
        link.ClearStartupPatch();
        return true;
    });

    public Task<StartupPatchInfo> ReadStartupPatchInfoAsync() => OnBoard(link.ReadStartupPatchInfo);

    /// <summary>The scope's sweeps come from the stream now (manual OP, design 4.11).</summary>
    public bool Streaming => streaming;

    /// <summary>Stream samples received and lost (FIFO or ring full) since the stream last started.</summary>
    public long StreamSamples { get; private set; }
    public long StreamLost { get; private set; }

    /// <summary>The board has the outside world (design 4.10): XADC inputs, DAC outputs, comparator pins.</summary>
    public bool OutsideWorld => link.Info is { } i && (i.Profile.Engine == EngineKind.Serial || i.WrapperVersion >= H.OutsideWorldVersion);

    /// <summary>The board reads its switches and buttons and drives its RGB LEDs itself (design 6.11).</summary>
    public bool BoardSupport => link.Info is { } i && (i.Profile.Engine == EngineKind.Serial || i.WrapperVersion >= H.BoardSupportVersion);

    /// <summary>The board reads its accelerometer into the patch (the MAX1000 from logic version 1.1, which its
    /// hello sends in the firmware field); on an older image the axes are values the IDE sets, as in SIM.</summary>
    public bool Accelerometer => link.Info is { } i && i.Profile.Capacity.Accels > 0 && i.Firmware >= SerialImage.AccelVersion;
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
        // the board support package: switches and buttons by their wrapper index, LED colours and their sources
        var keys = doc.Elements.Where(e => Panel.BoardSupport.IsKey(e.Kind))
            .Select(e => (e.Name, Index: Panel.BoardSupport.KeyIndex(e, profile), Negative: e.OffValue < 0, Value: Panel.BoardSupport.KeyValue(e))).ToArray();
        var colours = doc.Wires.Where(w => doc.Find(w.To) is { } light && Panel.BoardSupport.IsLight(light.Kind))
            .Select(w => (Index: Panel.BoardSupport.ColourIndex(doc[w.To], w.Port), Source: w.From)).ToArray();
        var axes = doc.Elements.Where(e => e.Kind == ElementKind.Accel).Select(e => (e.Name, Index: e.Number, e.Setting)).ToArray();
        int fullScale = SerialImage.AccelCode(doc.Run.AccelFullScale);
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
                writes.AddRange(profile.Load(table, 0));
                writes.AddRange(H.InitialValues(table));
                writes.Add(new(H.ClearStates, 0xFFFFF));
                writes.Add(new(H.Bank, 0));
                writes.Add(new(H.Period, (ulong)profile.PeriodClocks(table)));
                writes.Add(new(H.Mode, (ulong)Mode.IC));
            }
            else
            {
                // The engine keeps running frames while the ARM writes word by word, so an update is
                // framed by period 0 (no frame starts) and the period again: it lands between two
                // frames as a whole, as in SIM. Machine time counts frames; the pause is a few µs.
                writes.Add(new(H.Period, 0));
                if (old is not null && Simulator.SameStructure(old, table) && Simulator.SameStructure(boardTable, table))
                {
                    // the words that differ from the table on the board (a turned potentiometer)
                    writes.AddRange(profile.Coefficients(boardTable, [.. table.Terms.Select(t => t.Coefficient)], bank));
                }
                else
                {
                    // the new table into the other bank (frames go on in the live one), then values and switch
                    link.WriteAll(profile.Load(table, 1 - bank));
                    bank = 1 - bank;
                    writes.AddRange(H.InitialValues(table));
                    writes.Add(new(H.Bank, (ulong)bank));
                }
            }
            if (OutsideWorld)
            {
                // the analog inputs come from the ADC (Arty A0..A8, MAX1000 A0..A7), the comparators drive pins
                for (int n = 0; n < profile.AnalogInputs; n++)
                    writes.Add(new(H.InputMap + n, table.HasSlot($"A{n}") ? H.InputWord(table.SlotOf($"A{n}"), true) : 0));
                for (int k = 0; k < profile.ComparatorPins; k++)
                    writes.Add(new(H.PinMap + k, table.HasSlot($"C{k + 1}") ? H.PinWord(table.SlotOf($"C{k + 1}"), true) : 0));
            }
            else
                foreach (var (name, value) in inputs)
                    if (table.HasSlot(name))
                    {
                        long v = Math.Clamp(table.Formats.ToValue(value), -table.Formats.Limit, table.Formats.Limit);
                        writes.Add(new(H.Value + table.SlotOf(name), (ulong)v & 0xFFFF_FFFF));
                    }
            if (BoardSupport)
            {
                // the board writes its switches and buttons into their slots and lights the LEDs (design 6.11)
                for (int k = 0; k < profile.KeyMaps; k++)
                    writes.Add(new(H.KeyMap + k, keys.FirstOrDefault(x => x.Index == k) is { Name: not null } key && table.HasSlot(key.Name)
                        ? H.KeyWord(table.SlotOf(key.Name), true, key.Negative) : 0));
                for (int j = 0; j < profile.LedMaps; j++)
                    writes.Add(new(H.LedMap + j, colours.FirstOrDefault(x => x.Index == j) is { Source: not null } c && table.HasSlot(c.Source)
                        ? H.LedWord(table.SlotOf(c.Source), true) : 0));
            }
            else
                foreach (var key in keys)      // an older board image: the IDE's switches, as in SIM
                    if (table.HasSlot(key.Name))
                        writes.Add(new(H.Value + table.SlotOf(key.Name), (ulong)table.Formats.ToValue(key.Value) & 0xFFFF_FFFF));
            if (Accelerometer)
            {
                // the board writes each axis's readings into its slot; the chip's full scale when it changes
                writes.AddRange(Panel.BoardSupport.AccelMaps([.. axes.Select(a => (a.Name, a.Index))], table, profile));
                if (boardTable is null || fullScale != accelCode)
                {
                    writes.Add(new(SerialImage.AccelControl, (ulong)fullScale));
                    accelCode = fullScale;
                }
            }
            else
                foreach (var axis in axes)     // a board without the accelerometer: the axes' values, as in SIM
                    if (table.HasSlot(axis.Name))
                        writes.Add(new(H.Value + table.SlotOf(axis.Name), (ulong)table.Formats.ToValue(Math.Clamp(axis.Setting, -1, 1)) & 0xFFFF_FFFF));
            // a channel that is off reads a slot no element writes, kept at 0 (its output stays at 1.65 V)
            zeroSlot = table.SlotNames.Length < profile.MaxSlots ? profile.ZeroSlot : 0;
            writes.Add(new(H.Value + zeroSlot, 0));
            if (boardTable is not null)
                writes.Add(new(H.Period, (ulong)profile.PeriodClocks(table)));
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
            if (scope || newFrame || (capture is null && !streaming))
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
        // at most as many points as the board captures (the MAX1000 keeps 1,024): the sweep then fills the screen
        int points = Math.Min(SweepPoints, profile.CaptureSamples);
        capDecimation = Math.Max(1, (sweepFrames + points - 1) / points);
        // samples at the sweep's frames 1, 1 + decimation, ... up to its last frame (not into the next run)
        capLength = (int)Math.Min(profile.CaptureSamples, (sweepFrames - 1) / capDecimation + 1);
        capTimeout = mode == CaptureModel.OnRisingA ? sweepFrames : 0;     // as the scope's AUTO trigger
        capMode = mode;
        capHave = 0;
        long slots = 0;
        for (int ch = 0; ch < 4; ch++)
            slots |= (long)(channelSlot[ch] >= 0 ? channelSlot[ch] : zeroSlot) << (8 * ch);   // off: an output at 0
        if (link.Info is { CanStream: true } && runMode == RunMode.Manual && requested == Mode.OP && Rate / capDecimation <= H.StreamMaxRate)
        {
            // manual OP: the stream, sweep after sweep without a gap; the capture unit stays off (its
            // channel slots still drive the outputs)
            capture = null;
            link.WriteAll([new(H.CaptureSlots, (ulong)slots), new(H.CaptureArm, (ulong)CaptureModel.Off)]);
            link.StreamStart(capDecimation);
            streaming = true;
            streamPerSweep = (int)((sweepFrames - 1) / capDecimation + 1);
            streamRunStart = mode == CaptureModel.AtRunStart;     // the first sample is the run's first frame
            streamArmed = !streamRunStart;
            streamIndex = streamArmedAt = 0;
            streamLastA = double.NaN;
            StreamSamples = StreamLost = 0;
            return;
        }
        if (streaming)
        {
            link.StreamStart(0);
            streaming = false;
        }
        capture = new Sweep((string?[])channels.Clone(), capLength, capDecimation / Rate, SweepLength);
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
        if (streaming)
            ReadStream();
        else if (capture is not null && count > capHave)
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
        if (!streaming && state == CaptureModel.Armed && capMode == CaptureModel.AtRunStart && runMode == RunMode.Manual
            && requested == Mode.OP && (Mode)(w[0] & 3) == Mode.OP && w[2] > 1)
            Arm(ChannelATrigger);
        if (!streaming && state == CaptureModel.Done && capture is not null && capHave >= count)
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

    /// <summary>
    /// The stream's new samples into sweeps, as SIM makes them: the first from the run's start, then
    /// channel A rising through zero, or free running when A is off or crosses no zero for a sweep.
    /// </summary>
    private void ReadStream()
    {
        for (int round = 0; round < 4; round++)
        {
            var b = link.StreamRead();
            StreamLost = Math.Max(StreamLost, b.LostInFifo + b.LostInRing);
            StreamSamples += b.Count;
            for (int i = 0; i < b.Count; i++)
            {
                double a = Value(0, b.A[i]);
                streamIndex++;
                if (capture is null)
                {
                    bool go = false;
                    if (streamRunStart)
                    {
                        go = true;
                        streamRunStart = false;
                        trigger = TriggerSource.RunStart;
                    }
                    else if (streamArmed)
                    {
                        if (channelSlot[0] < 0 || streamIndex - streamArmedAt >= streamPerSweep)
                        {
                            go = true;
                            trigger = TriggerSource.Free;
                        }
                        else if (streamLastA < 0 && a >= 0)
                        {
                            go = true;
                            trigger = TriggerSource.ChannelA;
                        }
                    }
                    if (go)
                        capture = new Sweep((string?[])channels.Clone(), streamPerSweep, capDecimation / Rate, SweepLength);
                }
                if (capture is not null)
                {
                    capture.Add(a, Value(1, b.B[i]), Value(2, b.C[i]), Value(3, b.D[i]));
                    if (capture.Full)
                    {
                        Finish();
                        streamArmed = true;
                        streamArmedAt = streamIndex;
                    }
                }
                streamLastA = a;
            }
            if (b.Count < link.MaxWords / 4)
                break;
        }
        double Value(int ch, short s) => channelSlot[ch] >= 0 ? s / 16384.0 : double.NaN;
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
