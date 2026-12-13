// Checks the board against the bit-exact model (design 7, phase 4) over the ARM program's serial protocol.
//
//   dotnet run --project tools/BoardCheck -- <port> info
//   dotnet run --project tools/BoardCheck -- <port> vectors     replays fpga/sim/vectors (stepped frames)
//   dotnet run --project tools/BoardCheck -- <port> live        every example in real time, captures compared
//   dotnet run --project tools/BoardCheck -- <port> machine     the IDE's Board machine: REP, manual OP, a turned pot, the 2 µs frame
//
// "vectors" is the RTL testbench over the serial port: every write, every frame stepped and compared.
// "live" runs every example as a single run on the engine's own frame clock (1 µs or 2 µs) and compares
// the capture of its scope channels and the integrator states with the model, sample for sample.

using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using AnalogComputer.Engine;
using AnalogComputer.Panel;
using H = AnalogComputer.Engine.HardwareImage;

if (args.Length < 2)
{
    Console.WriteLine("usage: BoardCheck <port> info|vectors|live|machine");
    return 2;
}
if (args[1] == "machine")
    return MachineCheck.Run(args[0]);

using var port = new SerialPort(args[0], BoardLink.Baud) { ReadTimeout = 3000, WriteTimeout = 3000, ReadBufferSize = 1 << 17 };
port.Open();
port.DiscardInBuffer();
using var link = new BoardLink(port.BaseStream);
var info = link.Connect();
Console.WriteLine($"board: id {info.Id:X8}, wrapper {info.WrapperVersion:X8}, engine clock {info.ClockHz / 1e6:0} MHz, " +
                  $"firmware {info.FirmwareText}, {info.CaptureSamples} capture samples, payload {info.MaxPayload}");

return args[1] switch
{
    "info" => 0,
    "vectors" => Checks.Vectors(link),
    "live" => Checks.Live(link),
    _ => 2,
};

static class Checks
{
    public static int Vectors(BoardLink link)
    {
        string root = FindRoot();
        var list = File.ReadAllLines(Path.Combine(root, "fpga", "sim", "vectors", "vectors.lst"));
        int totalErrors = 0;
        var watch = Stopwatch.StartNew();
        foreach (var file in list)
        {
            var path = Path.IsPathRooted(file) ? file : Path.Combine(root, file);
            totalErrors += new Replay(link, path).Run();
        }
        Console.WriteLine($"{(totalErrors == 0 ? "ALL PASS" : "FAILED")}: {list.Length} files, {totalErrors} mismatches, {watch.Elapsed.TotalSeconds:0} s");
        return totalErrors == 0 ? 0 : 1;
    }

    public static int Live(BoardLink link)
    {
        int totalErrors = 0;
        foreach (var ex in ExampleLibrary.All)
        {
            var doc = ex.Build();
            var (table, error) = PanelCompiler.Build(doc);
            if (table is null)
            {
                Console.WriteLine($"FAIL {ex.Title}: {error}");
                totalErrors++;
                continue;
            }
            totalErrors += LiveRun(link, ex.Title, doc, table);
        }
        Console.WriteLine($"{(totalErrors == 0 ? "ALL PASS" : "FAILED")}: {ExampleLibrary.All.Count} examples, {totalErrors} mismatches");
        return totalErrors == 0 ? 0 : 1;
    }

    /// <summary>One single run in real time: IC, OP for the example's OP time (at most 2 s), the capture from the run's start.</summary>
    private static int LiveRun(BoardLink link, string title, PanelDocument doc, Table t)
    {
        var f = t.Formats;
        double opSeconds = Math.Min(doc.Run.OpSeconds, 2);
        long ic = Math.Max(1, (long)Math.Round(doc.Run.IcSeconds * f.FrameRate));
        long op = Math.Max(1, (long)Math.Round(opSeconds * f.FrameRate));
        var cap = new CaptureModel { Decimation = Math.Max(1, (op + 3999) / 4000) };
        cap.Length = (int)Math.Min(H.CaptureSamples, op / cap.Decimation);
        string?[] names = doc.Scope.Channels;
        for (int c = 0; c < 4; c++)
            cap.Slots[c] = names[c] is { } n && t.HasSlot(n) ? t.SlotOf(n) : 0;
        cap.Arm(CaptureModel.AtRunStart);

        // the board: set up in step mode, start the run, then the frame clock
        link.ResetEngine();
        var w = new List<HardwareWrite>();
        w.AddRange(H.Load(t, 0));
        w.AddRange(H.InitialValues(t));
        w.Add(new(H.ClearStates, 0xFFFFF));
        w.Add(new(H.Bank, 0));
        w.Add(new(H.CaptureSlots, (ulong)cap.SlotWord));
        w.Add(new(H.CaptureDecimation, (ulong)cap.Decimation));
        w.Add(new(H.CaptureLength, (ulong)cap.Length));
        w.Add(new(H.CaptureTimeout, 0));
        w.Add(new(H.CaptureArm, CaptureModel.AtRunStart));
        w.Add(new(H.IcFrames, (ulong)ic));
        w.Add(new(H.OpFrames, (ulong)op));
        w.Add(new(H.Start, 2));
        link.WriteAll(w);
        var watch = Stopwatch.StartNew();
        link.WriteOne(H.Period, (ulong)H.PeriodClocks(t));

        // the model meanwhile
        var e = new AnalogComputer.Engine.Engine(t, Integration.SemiImplicit);
        e.StartSingle(ic, op);
        for (long k = 0; k < ic + op; k++)
        {
            e.Step();
            cap.AfterFrame(e);
        }

        // wait for the run's end: the capture done and the sequencer in HOLD
        double expected = (ic + op) * f.FrameSeconds;
        while (true)
        {
            var s = link.ReadRanges([(H.ReadStatus, 3), (H.ReadCaptureStatus, 1)]);
            if (((s[3] >> 16) & 3) == CaptureModel.Done && (Mode)(s[0] & 3) == Mode.HOLD && s[2] >= op)
                break;
            if (watch.Elapsed.TotalSeconds > expected + 10)
            {
                Console.WriteLine($"FAIL {title}: the run did not end (status {s[0]:X}, run frames {s[2]}, capture {s[3]:X})");
                return 1;
            }
            Thread.Sleep(20);
        }
        double took = watch.Elapsed.TotalSeconds;
        link.WriteOne(H.Period, 0);    // stop the frame clock: states and values stay as they are

        int errors = 0;
        var st = link.ReadRanges([(H.ReadCaptureStatus, 2), (H.ReadLate, 1), (H.ReadMaxClocks, 1)]);
        if ((st[0] & 0x1FFF) != cap.Count)
            Report(ref errors, title, $"capture count {st[0] & 0x1FFF}, model {cap.Count}");
        if (st[1] != cap.TriggerRunFrames)
            Report(ref errors, title, $"capture trigger at run frame {st[1]}, model {cap.TriggerRunFrames}");
        if (st[2] != 0)
            Report(ref errors, title, $"{st[2]} late frames");
        for (int c = 0; c < 4; c++)
        {
            var got = link.ReadBlock(H.ReadCapture + c * 0x1000, cap.Count);
            for (int i = 0; i < cap.Count; i++)
                if (got[i] != cap.Data[c][i])
                {
                    Report(ref errors, title, $"channel {c} sample {i}: {got[i]:X8}, model {cap.Data[c][i]:X8}");
                    break;
                }
        }
        var units = H.Units(t);
        for (int i = 0; i < t.Entries.Length; i++)
            if (t.Entries[i].Kind == OpKind.Integrator)
            {
                ulong s = link.ReadOne(H.ReadState + units[i]);
                if (s != (ulong)e.RawState(t.Entries[i].Name))
                    Report(ref errors, title, $"{t.Entries[i].Name} state {s:X16}, model {(ulong)e.RawState(t.Entries[i].Name):X16}");
            }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{(errors == 0 ? "PASS" : "FAIL")} {title,-45} {f.FrameSeconds * 1e6:0} µs frame, {ic + op} frames in {took:0.00} s " +
            $"(run {expected:0.00} s), {cap.Count} x 4 samples, longest frame {st[3]} clocks"));
        return errors;
    }

    private static void Report(ref int errors, string title, string what)
    {
        if (errors++ < 10)
            Console.WriteLine($"  {title}: {what}");
    }

    public static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "AnalogComputer.slnx")))
            d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}

/// <summary>One vector file of tools/RtlVectors over the serial port, as fpga/sim/tb_engine.sv replays it.</summary>
sealed class Replay(BoardLink link, string path)
{
    private readonly List<HardwareWrite> pending = [];
    private int errors, slots, frames;
    private string title = Path.GetFileName(path);

    private void Fail(string what)
    {
        if (errors++ < 10)
            Console.WriteLine($"  {title}: {what}");
    }

    private void Flush()
    {
        if (pending.Count > 0)
            link.WriteAll(pending);
        pending.Clear();
    }

    public int Run()
    {
        link.ResetEngine();
        var watch = Stopwatch.StartNew();
        int checkedFrames = 0, captures = 0;
        using var r = new StreamReader(path);
        var tokens = new Queue<string>();
        string? Next()
        {
            while (tokens.Count == 0)
            {
                var line = r.ReadLine();
                if (line is null)
                    return null;
                if (line.StartsWith('#'))
                {
                    title = line[1..].Trim();
                    continue;
                }
                foreach (var tok in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    tokens.Enqueue(tok);
            }
            return tokens.Dequeue();
        }
        int Int() => int.Parse(Next()!, CultureInfo.InvariantCulture);
        uint Hex32() => uint.Parse(Next()!, NumberStyles.HexNumber);
        ulong Hex64() => ulong.Parse(Next()!, NumberStyles.HexNumber);

        string? cmd;
        while ((cmd = Next()) is not null && cmd != "END")
        {
            switch (cmd)
            {
                case "N":
                    slots = Int();
                    break;
                case "W":
                {
                    int a = (int)Hex32();
                    pending.Add(new(a, Hex64()));
                    break;
                }
                case "F":
                {
                    int mode = Int();
                    frames = Int();
                    long runFrames = long.Parse(Next()!, CultureInfo.InvariantCulture);
                    int anyOvl = Int();
                    pending.Add(new(H.Step, 1));
                    Flush();
                    uint[] w;
                    do
                        w = link.ReadRanges([(H.ReadStatus, 3), (H.ReadValue, slots)]);
                    while ((w[0] & 0x10) == 0);           // idle: the frame is done
                    checkedFrames++;
                    if ((w[0] & 3) != mode) Fail($"frame {frames}: mode {w[0] & 3}, model {mode}");
                    if (((w[0] >> 2) & 1) != anyOvl) Fail($"frame {frames}: any overload {(w[0] >> 2) & 1}, model {anyOvl}");
                    if (w[1] != frames) Fail($"frame count {w[1]}, model {frames}");
                    if (w[2] != runFrames) Fail($"frame {frames}: run frames {w[2]}, model {runFrames}");
                    for (int s = 0; s < slots; s++)
                    {
                        uint x = Hex32();
                        if (w[3 + s] != x) Fail($"frame {frames} slot {s}: {w[3 + s]:X8}, model {x:X8}");
                    }
                    break;
                }
                case "P":
                {
                    Flush();
                    var w = link.ReadBlock(H.ReadPeak, slots);
                    for (int s = 0; s < slots; s++)
                    {
                        uint x = Hex32();
                        if (w[s] != x) Fail($"after frame {frames}: peak of slot {s} {w[s]:X8}, model {x:X8}");
                    }
                    break;
                }
                case "O":
                {
                    Flush();
                    var w = link.ReadBlock(H.ReadOverload, 8);
                    for (int k = 0; k < 8; k++)
                    {
                        uint x = Hex32();
                        if (w[k] != x) Fail($"after frame {frames}: overload word {k} {w[k]:X8}, model {x:X8}");
                    }
                    break;
                }
                case "S":
                case "G":
                {
                    Flush();
                    int unit = Int();
                    ulong x = Hex64();
                    ulong got = link.ReadOne((cmd == "S" ? H.ReadState : H.ReadPhase) + unit);
                    if (got != x) Fail($"after frame {frames}: {cmd}{unit} state {got:X16}, model {x:X16}");
                    break;
                }
                case "C":
                {
                    Flush();
                    int state = Int(), count = Int();
                    long trig = long.Parse(Next()!, CultureInfo.InvariantCulture);
                    int to = Int();
                    var st = link.ReadRanges([(H.ReadCaptureStatus, 2)]);
                    if (((st[0] >> 16) & 3) != state || (st[0] & 0x1FFF) != count || (count > 0 && ((st[0] >> 18) & 1) != to))
                        Fail($"after frame {frames}: capture status {st[0]:X}, model state {state} count {count} timeout {to}");
                    if (count > 0 && st[1] != trig)
                        Fail($"after frame {frames}: capture trigger {st[1]}, model {trig}");
                    for (int c = 0; c < 4; c++)
                    {
                        var got = count > 0 ? link.ReadBlock(H.ReadCapture + c * 0x1000, count) : [];
                        for (int i = 0; i < count; i++)
                        {
                            uint x = Hex32();
                            if (got[i] != x) Fail($"after frame {frames}: capture channel {c} sample {i} {got[i]:X8}, model {x:X8}");
                        }
                    }
                    captures++;
                    break;
                }
                default:
                    Fail($"unknown line {cmd}");
                    return errors;
            }
        }
        Console.WriteLine($"{(errors == 0 ? "PASS" : "FAIL")} {title,-45} frames {checkedFrames,5}  captures {captures}  mismatches {errors}  {watch.Elapsed.TotalSeconds:0} s");
        return errors;
    }
}

/// <summary>The IDE's machine for the board (AnalogComputer.Panel.Board), driven as the IDE drives it.</summary>
static class MachineCheck
{
    private static int errors;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
        if (!ok)
            errors++;
    }

    private static Snapshot? WaitFor(Board b, Func<Snapshot, bool> done, double seconds)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed.TotalSeconds < seconds)
        {
            if (b.Lost)
                return null;
            if (b.Latest is { } s && done(s))
                return s;
            Thread.Sleep(20);
        }
        return b.Latest;
    }

    public static int Run(string port)
    {
        using var b = Board.Open(port);
        Console.WriteLine($"{b.Name}: firmware {b.Info?.FirmwareText}");

        // REP: every run starts a sweep; the sweep is the model's run, sample for sample
        var ex = ExampleLibrary.All[0];
        var doc = ex.Build();
        doc.Run.OpSeconds = 0.2;
        doc.Run.IcSeconds = 0.01;
        b.Apply(doc);
        b.Repetitive(doc.Run);
        var s = WaitFor(b, x => x.RunMode == RunMode.Repetitive && x.Finished.Count >= 2, 5);
        Check(s is not null && s.Finished.Count >= 2, $"{ex.Title}, REP: {s?.Finished.Count ?? 0} sweeps in 5 s, trigger {s?.Trigger}, fault {b.Fault ?? "none"}");
        if (s is not null && s.Finished.Count >= 1)
        {
            var sweep = s.Finished[0];
            var t = s.Table;
            long ic = (long)Math.Round(doc.Run.IcSeconds * t.Formats.FrameRate), op = (long)Math.Round(doc.Run.OpSeconds * t.Formats.FrameRate);
            long frames = op;
            long dec = Math.Max(1, (frames + 1999) / 2000);
            var cap = new CaptureModel { Decimation = dec, Length = (int)Math.Min(H.CaptureSamples, (frames - 1) / dec + 1) };
            for (int c = 0; c < 4; c++)
                cap.Slots[c] = doc.Scope.Channels[c] is { } n && t.HasSlot(n) ? t.SlotOf(n) : 0;
            cap.Arm(CaptureModel.AtRunStart);
            var e = new AnalogComputer.Engine.Engine(t, Integration.SemiImplicit);
            e.StartRepetitive(ic, op);
            for (long k = 0; k < ic + op; k++)
            {
                e.Step();
                cap.AfterFrame(e);
            }
            int bad = 0;
            for (int c = 0; c < 4; c++)
                if (doc.Scope.Channels[c] is not null)
                    for (int i = 0; i < Math.Min(sweep.Count, cap.Count); i++)
                        if (sweep.Samples[c][i] != (int)cap.Data[c][i] / (double)t.Formats.One)

                            bad++;
            Check(sweep.Count == cap.Count && bad == 0, $"REP sweep = the model's run: {sweep.Count} samples (model {cap.Count}), {bad} differ, dt {sweep.Dt * 1e6:0} µs");
            Check(s.Values.All(v => !double.IsNaN(v)) && s.Speed > 0.98 && s.Speed < 1.02, string.Create(CultureInfo.InvariantCulture, $"values and real time: speed {s.Speed:0.000}"));
        }

        // manual: IC, OP from IC starts a sweep at the run start; the next ones on channel A or AUTO
        b.IC();
        Thread.Sleep(200);
        b.OP();
        s = WaitFor(b, x => x.RunMode == RunMode.Manual && x.Mode == Mode.OP && x.Finished.Count >= 3, 5);
        Check(s is not null && s.Finished.Count >= 3, $"manual OP: {s?.Finished.Count ?? 0} sweeps, trigger now {s?.Trigger}");

        // a turned potentiometer: the same table, new coefficients
        var pot = doc.Elements.FirstOrDefault(x => x.Kind == ElementKind.Potentiometer);
        if (pot is not null)
        {
            pot.Setting *= 0.5;
            b.Apply(doc);
            Thread.Sleep(300);
            Check(b.Fault is null && !b.Lost, $"potentiometer {pot.Name} turned to {pot.Setting:0.###}: fault {b.Fault ?? "none"}");
        }

        // a patch for the 2 µs frame: the board's period follows, machine time stays right
        var chain = new PanelDocument();
        chain.Add(ElementType.Reference, 0, 0);
        chain.Add(ElementType.Integrator, 100, 0);
        chain.Connect("R1", "I1", "in1");
        for (int k = 1; k <= 24; k++)
        {
            chain.Add(ElementType.Summer, 100 * k, 200);
            chain.Connect(k == 1 ? "R1" : $"S{k - 1}", $"S{k}", "in1");
        }
        b.Apply(chain);
        b.IC();
        Thread.Sleep(200);
        b.OP();
        Thread.Sleep(1500);
        s = WaitFor(b, x => x.Table.Formats.FrameSeconds == 2e-6 && x.RunTime > 1, 5);
        double frameRate = 0;
        if (s is not null)
        {
            var s0 = s;
            Thread.Sleep(1000);
            var s1 = b.Latest!;
            frameRate = (s1.Frames - s0.Frames) / 1.0;
        }
        Check(s is not null && s.Table.Formats.FrameSeconds == 2e-6 && Math.Abs(frameRate - 5e5) < 3e4,
            string.Create(CultureInfo.InvariantCulture, $"2 µs frame: about {frameRate / 1e3:0} k frames a second, run time {s?.RunTime:0.00} s"));
        b.IC();
        Thread.Sleep(200);
        Console.WriteLine($"{(errors == 0 ? "ALL PASS" : "FAILED")}: machine check, {errors} failures");
        return errors == 0 ? 0 : 1;
    }
}