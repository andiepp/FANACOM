// Checks the board against the bit-exact model (design 7, phase 4) over the ARM program's serial protocol.
//
//   dotnet run --project tools/BoardCheck -- <port> info
//   dotnet run --project tools/BoardCheck -- <port> vectors     replays fpga/sim/vectors (stepped frames)
//   dotnet run --project tools/BoardCheck -- <port> live        every example in real time, captures compared
//   dotnet run --project tools/BoardCheck -- <port> machine     the IDE's Board machine: REP, manual OP, a turned pot, the 2 µs frame
//   dotnet run --project tools/BoardCheck -- <port> io          the outside world (4.10) with nothing wired: inputs, DAC codes, a comparator pin
//   dotnet run --project tools/BoardCheck -- <port> stream      the stream (4.11) at 40 kS/s against the model, sample for sample, nothing lost
//   dotnet run --project tools/BoardCheck -- <port> patch       the startup patch (4.11): store, read back, run as at power-up, clear
//   dotnet run --project tools/BoardCheck -- <port> keys [s]    switches, buttons, RGB LEDs (6.11): LED codes, then the keys by hand
//   dotnet run --project tools/BoardCheck -- <port> accel [s] [g]  the MAX1000's accelerometer: presence, reading rate, each axis's mean and noise
//   dotnet run --project tools/BoardCheck -- <port> tilt        the example "MAX1000: tilt the board" through the IDE's Board machine (board lying flat)
//
// Every check runs on either board (design 4.12): the board's hello names it, and the check takes that
// board's machine, image, inputs, pins, keys and LEDs. The MAX1000 has no stream and no startup patch.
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
    Console.WriteLine("usage: BoardCheck <port> info|vectors|live|machine|io|stream|patch|keys [seconds]");
    return 2;
}
if (args[1] == "machine")
    return MachineCheck.Run(args[0]);
if (args[1] == "tilt")
    return TiltCheck.Run(args[0]);

using var link = Board.Connect(args[0], 3000);   // 4 Mbaud, or 921,600 for firmware 1.0
var info = link.Info!;
Console.WriteLine($"board: id {info.Id:X8}, wrapper {info.WrapperVersion:X8}, engine clock {info.ClockHz / 1e6:0} MHz, " +
                  $"firmware {info.FirmwareText}, {info.CaptureSamples} capture samples, payload {info.MaxPayload}, {info.Profile.Name}");

return args[1] switch
{
    "info" => 0,
    "vectors" => Checks.Vectors(link, info.Profile),
    "live" => Checks.Live(link, info.Profile),
    "io" => IoCheck.Run(link, info),
    "stream" => StreamCheck.Run(link, info),
    "patch" => PatchCheck.Run(link, info),
    "keys" => KeysCheck.Run(link, info, args.Length > 2 ? double.Parse(args[2], CultureInfo.InvariantCulture) : 60),
    "accel" => AccelCheck.Run(link, info, args.Length > 2 ? double.Parse(args[2], CultureInfo.InvariantCulture) : 10,
                              args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 2),
    _ => 2,
};

/// <summary>The MAX1000's accelerometer (design/max1000-accelerometer.md, T3 … T5): WHO_AM_I, present and
/// running; the reading counter over the time (the data rate); each axis's mean and RMS noise in g.</summary>
/// <summary>T6 of the accelerometer: the tilt example on the board through the IDE's Board machine. The
/// board lies flat: AX is its small offset (not the example's SIM value 0.1), and the ball rolls slowly
/// downhill into a wall (|x| about 0.8).</summary>
static class TiltCheck
{
    public static int Run(string port)
    {
        using var b = Board.Open(port);
        Console.WriteLine($"{b.Name}: logic {b.Info?.FirmwareText}, {b.Profile.Name}, accelerometer {b.Accelerometer}");
        if (!b.Accelerometer)
        {
            Console.WriteLine("FAIL: the board has no accelerometer");
            return 1;
        }
        var doc = ExampleLibrary.TiltTheBoard();
        doc.Profile = b.Profile;
        doc.Run.Mode = RunMode.Manual;
        b.Apply(doc);
        b.IC();
        Thread.Sleep(200);
        b.OP();
        Thread.Sleep(6000);                                  // a slope of 1 % of a g rolls the ball 0.8 MU in about 2 s
        var s = b.Latest;
        double reg = (short)(b.ReadAsync(SerialImage.AccelMap, 1).Result[0] & 0xFFFF) / 32768.0;
        double ax = s?.Value("AX") ?? double.NaN, x = s?.Value("I2") ?? double.NaN;
        Console.WriteLine($"AX in its slot {ax:+0.0000;-0.0000} MU, the register {reg:+0.0000;-0.0000} MU; the ball at x = {x:+0.000;-0.000}; error {b.Error ?? b.Fault ?? "none"}");
        bool ok = Math.Abs(ax - reg) < 0.01 && Math.Abs(ax) < 0.05 && Math.Abs(Math.Abs(x) - 0.8) < 0.08 && Math.Sign(x) == Math.Sign(ax);
        b.IC();
        Console.WriteLine(ok ? "PASS" : "FAIL");
        return ok ? 0 : 1;
    }
}

static class AccelCheck
{
    public static int Run(BoardLink link, BoardInfo info, double seconds, int fullScaleG)
    {
        if (info.Profile.Capacity.Accels == 0 || info.Firmware < SerialImage.AccelVersion)
        {
            Console.WriteLine($"FAIL: {info.Profile.Name}, logic {info.FirmwareText}: no accelerometer (logic 1.1 has it)");
            return 1;
        }
        int code = SerialImage.AccelCode(fullScaleG);
        link.WriteOne(SerialImage.AccelControl, (ulong)code);
        Thread.Sleep(300);                                   // the chip's new full scale, then a few readings
        ulong c = link.ReadOne(SerialImage.AccelControl);
        bool present = (c >> 8 & 1) != 0, running = (c >> 9 & 1) != 0;
        int fs = SerialImage.AccelFullScales[(int)(c >> 16 & 3)];
        Console.WriteLine($"WHO_AM_I 0x{c & 0xFF:X2}, present {present}, running {running}, full scale ±{fs} g");
        bool ok = (c & 0xFF) == SerialImage.AccelWhoAmI && present && running && fs == fullScaleG;
        var axes = new[] { SerialImage.AccelMap, SerialImage.AccelMap + 1, SerialImage.AccelMap + 2 };
        var sums = new double[3];
        var squares = new double[3];
        var min = new double[] { 9, 9, 9 };
        var max = new double[] { -9, -9, -9 };
        int n = 0;
        long counted = 0;
        ulong lowBits = 0;                                   // the raw readings' bits: which ones the chip sets (resolution)
        var distinct = new HashSet<ulong>[] { [], [], [] };
        int last = (int)(link.ReadOne(axes[0]) >> 16 & 0xFFFF);
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed.TotalSeconds < seconds)
        {
            var v = link.ReadAll(axes);
            for (int k = 0; k < 3; k++)
            {
                lowBits |= v[k] & 0xFFFF;
                distinct[k].Add(v[k] & 0xFFFF);
                double g = (short)(v[k] & 0xFFFF) / 32768.0 * fs;
                sums[k] += g;
                squares[k] += g * g;
                min[k] = Math.Min(min[k], g);
                max[k] = Math.Max(max[k], g);
            }
            int count = (int)(v[0] >> 16 & 0xFFFF);
            counted += (count - last) & 0xFFFF;
            last = count;
            n++;
            Thread.Sleep(5);
        }
        double rate = counted / watch.Elapsed.TotalSeconds;
        Console.WriteLine($"{n} reads in {watch.Elapsed.TotalSeconds:0.0} s; readings {rate:0} per second (1344 expected)");
        int lowest = System.Numerics.BitOperations.TrailingZeroCount(lowBits | 0x10000);
        Console.WriteLine($"resolution: the lowest {lowest} bits always 0 ({16 - lowest} bits); distinct values X {distinct[0].Count}, Y {distinct[1].Count}, Z {distinct[2].Count}");
        ok &= Math.Abs(rate - 1344) < 1344 * 0.05;
        for (int k = 0; k < 3; k++)
        {
            double mean = sums[k] / n, rms = Math.Sqrt(Math.Max(0, squares[k] / n - mean * mean));
            Console.WriteLine($"A{"XYZ"[k]}: mean {mean,7:+0.000;-0.000} g  ({mean / fs,7:+0.0000;-0.0000} MU)  noise {rms * 1000,6:0.0} mg RMS  min {min[k],7:+0.000;-0.000}  max {max[k],7:+0.000;-0.000}");
        }
        Console.WriteLine(ok ? "PASS" : "FAIL");
        return ok ? 0 : 1;
    }
}

static class Checks
{
    public static int Vectors(BoardLink link, BoardProfile profile)
    {
        string root = FindRoot();
        // the serial engine has vectors of its own (tools/RtlVectors --serial): its small machine and table words
        var list = File.ReadAllLines(Path.Combine(root, "fpga", "sim", profile.Engine == EngineKind.Serial ? "vectors_serial" : "vectors", "vectors.lst"));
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

    public static int Live(BoardLink link, BoardProfile profile)
    {
        int totalErrors = 0, skipped = 0;
        foreach (var ex in ExampleLibrary.All)
        {
            var doc = ex.Build();
            bool small = profile != doc.Profile;
            doc.Profile = profile;
            var (table, error) = PanelCompiler.Build(doc);
            if (table is null && small)
            {
                // an example made for the full machine that the small one cannot hold
                Console.WriteLine($"SKIP {ex.Title,-45} {error}");
                skipped++;
                continue;
            }
            if (table is null)
            {
                Console.WriteLine($"FAIL {ex.Title}: {error}");
                totalErrors++;
                continue;
            }
            totalErrors += LiveRun(link, ex.Title, doc, table, profile);
        }
        Console.WriteLine($"{(totalErrors == 0 ? "ALL PASS" : "FAILED")}: {ExampleLibrary.All.Count - skipped} examples, {totalErrors} mismatches" +
                          (skipped > 0 ? $", {skipped} too big for the {profile.Name}" : ""));
        return totalErrors == 0 ? 0 : 1;
    }

    /// <summary>One single run in real time: IC, OP for the example's OP time (at most 2 s), the capture from the run's start.</summary>
    private static int LiveRun(BoardLink link, string title, PanelDocument doc, Table t, BoardProfile profile)
    {
        var f = t.Formats;
        double opSeconds = Math.Min(doc.Run.OpSeconds, 2);
        long ic = Math.Max(1, (long)Math.Round(doc.Run.IcSeconds * f.FrameRate));
        long op = Math.Max(1, (long)Math.Round(opSeconds * f.FrameRate));
        int points = Math.Min(4000, profile.CaptureSamples);
        var cap = new CaptureModel { Decimation = Math.Max(1, (op + points - 1) / points) };
        cap.Length = (int)Math.Min(profile.CaptureSamples, op / cap.Decimation);
        string?[] names = doc.Scope.Channels;
        for (int c = 0; c < 4; c++)
            cap.Slots[c] = names[c] is { } n && t.HasSlot(n) ? t.SlotOf(n) : 0;
        cap.Arm(CaptureModel.AtRunStart);

        // the board: set up in step mode, start the run, then the frame clock
        link.ResetEngine();
        var w = new List<HardwareWrite>();
        w.AddRange(profile.Load(t, 0));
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
        link.WriteOne(H.Period, (ulong)profile.PeriodClocks(t));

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
        var units = profile.Units(t);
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
    private int errors, slots, frames, kClocks = -1;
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
                case "K":
                    kClocks = Int();        // the serial engine: the clocks of every frame, as SerialImage counts them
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
                    if (kClocks >= 0 && link.ReadOne(H.ReadLastClocks) is var lc && (long)lc != kClocks)
                        Fail($"frame {frames}: {lc} clocks, SerialImage {kClocks}");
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
    private static BoardProfile profile = BoardProfile.ArtyZ7;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
        if (!ok)
            errors++;
    }

    /// <summary>A new patch for the connected board's machine.</summary>
    private static PanelDocument NewDoc() => new() { Profile = profile };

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

    /// <summary>The model's capture of one REP run of the document, as the board arms it.</summary>
    private static CaptureModel ModelRun(PanelDocument doc, Table t)
    {
        long ic = (long)Math.Round(doc.Run.IcSeconds * t.Formats.FrameRate), op = (long)Math.Round(doc.Run.OpSeconds * t.Formats.FrameRate);
        int points = Math.Min(2000, profile.CaptureSamples);           // as the Board machine spaces a sweep
        long dec = Math.Max(1, (op + points - 1) / points);
        var cap = new CaptureModel { Decimation = dec, Length = (int)Math.Min(profile.CaptureSamples, (op - 1) / dec + 1) };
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
        return cap;
    }

    /// <summary>A REP sweep that started after <paramref name="before"/> finished (the second new one: the first may straddle a change).</summary>
    private static Sweep? NextCleanSweep(Board b, Sweep? before, double seconds)
    {
        var s = WaitFor(b, x => x.Finished.Count >= 2 && x.Finished[0] != before && x.Finished[1] != before, seconds);
        return s is not null && s.Finished.Count >= 2 && s.Finished[0] != before && s.Finished[1] != before ? s.Finished[0] : null;
    }

    /// <summary>The sweep against the model's run, sample for sample; returns channel A's peak.</summary>
    private static double CompareRun(Sweep? sweep, PanelDocument doc, string what)
    {
        var t = PanelCompiler.Build(doc).Table!;
        var cap = ModelRun(doc, t);
        int bad = 0;
        double peak = 0;
        if (sweep is not null)
            for (int c = 0; c < 4; c++)
                if (doc.Scope.Channels[c] is not null)
                    for (int i = 0; i < Math.Min(sweep.Count, cap.Count); i++)
                    {
                        if (sweep.Samples[c][i] != (int)cap.Data[c][i] / (double)t.Formats.One)
                            bad++;
                        if (c == 0)
                            peak = Math.Max(peak, Math.Abs(sweep.Samples[c][i]));
                    }
        if (bad > 0 && sweep is not null && Environment.GetEnvironmentVariable("BOARDCHECK_DUMP") == "1")
        {
            Console.WriteLine("  slots: " + string.Join(", ", t.SlotNames.Select((n, i) => $"{i}={n}")) + "; constants: " + string.Join(", ", t.Constants.Select(c => $"{c.Slot}:{c.Value}")));
            for (int i = 0; i < 6; i++)
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {i}: board {sweep.Samples[0][i]:0.000000}  model {(int)cap.Data[0][i] / (double)t.Formats.One:0.000000}"));
        }
        Check(sweep is not null && sweep.Count == cap.Count && bad == 0,
            string.Create(CultureInfo.InvariantCulture, $"{what}: {sweep?.Count ?? 0} samples (model {cap.Count}), {bad} differ, channel A peak {peak:0.0000}"));
        return peak;
    }

    /// <summary>The first sweep of a manual OP from the stream against the model: samples at OP frames 1, 1 + d, ..., 16 bits each.</summary>
    private static void CompareStreamSweep(Sweep sweep, PanelDocument doc)
    {
        var t = PanelCompiler.Build(doc).Table!;
        long d = Math.Max(1, (long)Math.Round(sweep.Dt * t.Formats.FrameRate));
        var e = new AnalogComputer.Engine.Engine(t, Integration.SemiImplicit);
        e.Step(100);
        e.SetMode(Mode.OP);
        int bad = 0;
        for (int i = 0; i < sweep.Count; i++)
        {
            e.Step(i == 0 ? 1 : d);
            for (int c = 0; c < 4; c++)
                if (doc.Scope.Channels[c] is { } n && t.HasSlot(n)
                    && sweep.Samples[c][i] != H.StreamCode((int)(uint)e.RawValue(t.SlotOf(n))) / 16384.0)
                    bad++;
        }
        Check(sweep.Count > 100 && bad == 0, $"manual OP, the first sweep from the stream = the model's run: {sweep.Count} samples every {d} frames, {bad} differ");
    }

    /// <summary>The engine's frames a second: its frame counter read twice, 2 s apart (the display's snapshots come at uneven times).</summary>
    private static double FrameRate(Board b)
    {
        long f0 = b.ReadAsync(H.ReadStatus + 1, 1).Result[0];
        var w = Stopwatch.StartNew();
        Thread.Sleep(2000);
        long f1 = b.ReadAsync(H.ReadStatus + 1, 1).Result[0];
        return (uint)(f1 - f0) / w.Elapsed.TotalSeconds;
    }

    public static int Run(string port)
    {
        using var b = Board.Open(port);
        profile = b.Profile;
        Console.WriteLine($"{b.Name}: firmware {b.Info?.FirmwareText}, {profile.Name}");

        // the outputs (4.10): a scope channel that is off stays at 0 (code 32768), one that is on follows its slot
        if (b.OutsideWorld)
        {
            var gen = NewDoc();
            var g1 = gen.Add(ElementType.Generator, 0, 0);
            g1.Frequency = 200;
            g1.Setting = 0.8;
            b.Apply(gen);
            b.OP();
            Thread.Sleep(300);
            var off = b.ReadAsync(H.ReadDac, 4).Result.Select(x => x & 0xFFFF).ToArray();
            Check(off.All(x => x == 32768), $"G1 alone, all channels off: output codes {string.Join(", ", off)} (all 32768)");
            gen.Scope.Channels[0] = "G1";
            b.Apply(gen);
            Thread.Sleep(300);
            var codes = Enumerable.Range(0, 20).Select(_ => b.ReadAsync(H.ReadDac, 4).Result.Select(x => x & 0xFFFF).ToArray()).ToArray();
            int lo = (int)codes.Min(c => c[0]), hi = (int)codes.Max(c => c[0]);
            Check(hi - lo > 10000 && codes.All(c => c[1] == 32768 && c[2] == 32768 && c[3] == 32768),
                $"channel A on G1: output A between {lo} and {hi} in 20 reads, B..D at 32768");
            b.IC();
        }
        // REP: every run starts a sweep; the sweep is the model's run, sample for sample
        var ex = ExampleLibrary.All[0];
        var doc = ex.Build();
        doc.Profile = profile;
        doc.Run.OpSeconds = 0.2;
        doc.Run.IcSeconds = 0.01;
        b.Apply(doc);
        b.Repetitive(doc.Run);
        var s = WaitFor(b, x => x.RunMode == RunMode.Repetitive && x.Finished.Count >= 2, 5);
        Check(s is not null && s.Finished.Count >= 2, $"{ex.Title}, REP: {s?.Finished.Count ?? 0} sweeps in 5 s, trigger {s?.Trigger}, fault {b.Fault ?? "none"}");
        CompareRun(s?.Finished[0], doc, "REP sweep = the model's run");
        if (s?.Finished[0] is { } full)
            Check(full.Count * full.Dt >= 0.98 * doc.Run.OpSeconds, string.Create(CultureInfo.InvariantCulture,
                $"the sweep spans the run: {full.Count} samples every {full.Dt * 1e6:0} µs = {full.Count * full.Dt * 1e3:0.0} ms of {doc.Run.OpSeconds * 1e3:0} ms"));
        if (s is not null)
        {
            double rate = FrameRate(b), want = s.Table.Formats.FrameRate;
            Check(s.Values.All(v => !double.IsNaN(v)) && Math.Abs(rate / want - 1) < 0.02,
                string.Create(CultureInfo.InvariantCulture, $"values and real time: {rate / 1e6:0.000} M frames a second (frame {1e6 / want:0} µs)"));
        }

        // a turned potentiometer in REP (G1 -> P1 -> S1, +1 -> P2 -> S1): the next sweep is the model's run at the new setting
        var knob = NewDoc();
        var g = knob.Add(ElementType.Generator, 0, 0);
        g.Frequency = 500;
        g.Setting = 0.5;
        knob.Add(ElementType.Reference, 0, 200).Setting = 1;
        var p1 = knob.Add(ElementType.Potentiometer, 150, 0);
        knob.Add(ElementType.Potentiometer, 150, 200).Setting = 0.1;
        knob.Add(ElementType.Summer, 300, 100);
        knob.Connect("G1", "P1", "in");
        knob.Connect("P1", "S1", "in1");
        knob.Connect("R1", "P2", "in");
        knob.Connect("P2", "S1", "in4");
        knob.Scope.Channels[0] = "S1";
        knob.Run.IcSeconds = 0.1;
        knob.Run.OpSeconds = 0.1;
        double last = 0;
        foreach (double setting in new[] { 0.9, 0.2, 0.6 })
        {
            p1.Setting = setting;
            var before = b.Latest?.Finished.FirstOrDefault();
            b.Apply(knob);
            if (setting == 0.9)
                b.Repetitive(knob.Run);
            double peak = CompareRun(NextCleanSweep(b, before, 5), knob, string.Create(CultureInfo.InvariantCulture, $"REP, P1 at {setting}"));
            Check(Math.Abs(peak - (0.5 * setting + 0.1)) < 0.01 && peak != last,
                string.Create(CultureInfo.InvariantCulture, $"P1 at {setting}: channel A peak {peak:0.000}, expected about {0.5 * setting + 0.1:0.000}"));
            last = peak;
        }
        b.Apply(doc);
        // manual: IC, OP from IC starts a sweep at the run start; the next ones on channel A or AUTO
        b.IC();
        Thread.Sleep(200);
        b.OP();
        s = WaitFor(b, x => x.RunMode == RunMode.Manual && x.Mode == Mode.OP && x.Finished.Count >= 3, 5);
        Check(s is not null && s.Finished.Count >= 3, $"manual OP: {s?.Finished.Count ?? 0} sweeps, trigger now {s?.Trigger}");
        if (b.Info is { CanStream: true } && s is not null && s.Finished.Count >= 3)
        {
            // the sweeps of a manual OP come from the stream (4.11): the first is the model's run from OP
            Check(b.Streaming && b.StreamLost == 0, $"manual OP from the stream: {b.StreamSamples:N0} samples, {b.StreamLost} lost");
            CompareStreamSweep(s.Finished[^1], doc);
        }

        // a turned potentiometer: the same table, new coefficients
        var pot = doc.Elements.FirstOrDefault(x => x.Kind == ElementKind.Potentiometer);
        if (pot is not null)
        {
            pot.Setting *= 0.5;
            b.Apply(doc);
            Thread.Sleep(300);
            Check(b.Fault is null && !b.Lost, $"manual OP, potentiometer {pot.Name} turned to {pot.Setting:0.###}: fault {b.Fault ?? "none"}");
        }

        // a patch for a longer frame (2 µs on the Arty, 5 µs on the MAX1000): the board's period follows, machine time stays right
        var chain = NewDoc();
        chain.Add(ElementType.Reference, 0, 0);
        chain.Add(ElementType.Integrator, 100, 0);
        chain.Connect("R1", "I1", "in1");
        int chainLength = profile.Engine == EngineKind.Serial ? 16 : 24;
        for (int k = 1; k <= chainLength; k++)
        {
            chain.Add(ElementType.Summer, 100 * k, 200);
            chain.Connect(k == 1 ? "R1" : $"S{k - 1}", $"S{k}", "in1");
        }
        b.Apply(chain);
        b.IC();
        Thread.Sleep(200);
        b.OP();
        Thread.Sleep(1500);
        double longer = profile.FrameChoices[1];
        s = WaitFor(b, x => x.Table.Formats.FrameSeconds == longer && x.RunTime > 1, 5);
        double frameRate = s is not null ? FrameRate(b) : 0;
        Check(s is not null && s.Table.Formats.FrameSeconds == longer && Math.Abs(frameRate * longer - 1) < 0.02,
            string.Create(CultureInfo.InvariantCulture, $"{longer * 1e6:0} µs frame: about {frameRate / 1e3:0} k frames a second, run time {s?.RunTime:0.00} s"));
        b.IC();
        Thread.Sleep(200);
        Console.WriteLine($"{(errors == 0 ? "ALL PASS" : "FAILED")}: machine check, {errors} failures");
        return errors == 0 ? 0 : 1;
    }
}
/// <summary>The outside world (design 4.10) on the board, with nothing wired to it.</summary>
static class IoCheck
{
    private static int errors;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
        if (!ok)
            errors++;
    }

    public static int Run(BoardLink link, BoardInfo info)
    {
        var profile = info.Profile;
        bool serial = profile.Engine == EngineKind.Serial;
        if (!serial && info.WrapperVersion < H.OutsideWorldVersion)
        {
            Console.WriteLine($"FAIL the board's wrapper {info.WrapperVersion:X8} has no outside world (needs {H.OutsideWorldVersion:X8})");
            return 1;
        }
        // A0..A8 (MAX1000: A0..A7) into summers, so each has a slot; C1 switches +1/-1 on a 1234.5 Hz sine
        int inputs = profile.AnalogInputs, pins = profile.ComparatorPins;
        var doc = new PanelDocument { Profile = profile };
        for (int n = 0; n < inputs; n++)
        {
            doc.Add(ElementType.Input, 0, 60 * n);
            doc.Add(ElementType.Summer, 150, 60 * n);
            doc.Connect($"A{n}", $"S{n + 1}", "in1");
        }
        var g = doc.Add(ElementType.Generator, 300, 0);
        g.Frequency = 1234.5;
        g.Setting = 1;
        doc.Add(ElementType.Reference, 300, 100).Setting = 1;
        doc.Add(ElementType.Reference, 300, 200).Setting = -1;
        doc.Add(ElementType.Comparator, 450, 100);
        doc.Connect("G1", "C1", "c");
        doc.Connect("R1", "C1", "a");
        doc.Connect("R2", "C1", "b");
        var t = PanelCompiler.Build(doc).Table!;
        int[] inSlot = [.. Enumerable.Range(0, inputs).Select(n => t.SlotOf($"A{n}"))];
        int sC = t.SlotOf("C1"), sP = t.SlotOf("R1"), sM = t.SlotOf("R2");

        link.ResetEngine();
        var w = new List<HardwareWrite>();
        w.AddRange(profile.Load(t, 0));
        w.AddRange(H.InitialValues(t));
        w.Add(new(H.ClearStates, 0xFFFFF));
        w.Add(new(H.Bank, 0));
        w.Add(new(H.CaptureSlots, (ulong)(inSlot[0] | sC << 8 | sP << 16 | sM << 24)));
        for (int n = 0; n < inputs; n++)
            w.Add(new(H.InputMap + n, H.InputWord(inSlot[n], true)));
        w.Add(new(H.PinMap, H.PinWord(sC, true)));
        w.Add(new(H.Period, (ulong)profile.PeriodClocks(t)));
        w.Add(new(H.Mode, (ulong)Mode.OP));
        link.WriteAll(w);
        Thread.Sleep(100);

        // every input converts: about 87 kS/s each on the Arty, 31 kS/s on the MAX1000 (1 MS/s, 4 conversions an input, 8 inputs)
        double nominal = serial ? 1e6 / 32 : 87e3;
        var watch = Stopwatch.StartNew();
        var c0 = link.ReadBlock(H.InputMap, inputs);
        Thread.Sleep(300);
        var c1 = link.ReadBlock(H.InputMap, inputs);
        double dt = watch.Elapsed.TotalSeconds;
        for (int n = 0; n < inputs; n++)
        {
            double rate = (ushort)((c1[n] >> 16) - (c0[n] >> 16)) / dt;    // the count is 16 bits: wraps after 0.75 s (Arty)
            double volts = (c1[n] & 0xFFFF) / 65536.0 * (serial || n < 6 ? 3.3 : 1.0);
            Check(rate > nominal * 0.6 && rate < nominal * 1.6, string.Create(CultureInfo.InvariantCulture,
                $"A{n}: {rate / 1e3:0.0} kS/s, result {c1[n] & 0xFFFF:X4} ({volts:0.000} V {(serial || n < 6 ? "at the pin" : "between the pins")})"));
        }

        // the slot holds the result as Q2.30 (read right after the result: an open input wanders a little)
        for (int n = 0; n < inputs; n++)
        {
            var r = link.ReadAll([H.InputMap + n, H.ReadValue + inSlot[n]]);
            double expect = H.InputValue((int)(r[0] & 0xFFFF)) / (double)(1L << 30);
            double got = (int)(uint)r[1] / (double)(1L << 30);
            Check(Math.Abs(got - expect) < 0.02, string.Create(CultureInfo.InvariantCulture, $"A{n} in its slot: {got:+0.0000;-0.0000} MU, from the result {expect:+0.0000;-0.0000}"));
        }

        // DAC codes: C = +1, D = -1 exactly; B is C1 (+1 or -1); A follows A0
        var d = link.ReadBlock(H.ReadDac, 4);
        int plus = H.DacCode(1 << 30), minus = H.DacCode(-(1 << 30));
        Check((d[2] & 0xFFFF) == plus && (d[3] & 0xFFFF) == minus, $"DAC C (+1) code {d[2] & 0xFFFF} = {plus}, D (-1) code {d[3] & 0xFFFF} = {minus}");
        Check((d[1] & 0xFFFF) == plus || (d[1] & 0xFFFF) == minus, $"DAC B (C1, +-1) code {d[1] & 0xFFFF}");
        var a = link.ReadAll([H.ReadValue + inSlot[0], H.ReadDac]);
        int expectA = H.DacCode((int)(uint)a[0]);
        Check(Math.Abs((int)(a[1] & 0xFFFF) - expectA) < 200, $"DAC A (A0) code {a[1] & 0xFFFF}, from its slot {expectA}");

        // the comparator pin follows C1's decision: high about half the time
        int high = 0, reads = 300;
        bool mapOk = true;
        for (int i = 0; i < reads; i++)
        {
            ulong p = link.ReadOne(H.PinMap);
            high += (int)(p >> 16) & 1;
            mapOk &= (p & 0x1FF) == (ulong)(0x100 | sC);
        }
        var others = link.ReadBlock(H.PinMap + 1, pins - 1);
        Check(mapOk && high > reads / 5 && high < reads * 4 / 5 && others.All(x => (x >> 16 & 1) == 0),
            serial ? $"pin D12 on C1: high in {high} of {reads} reads; D13 low" : $"pin IO4 on C1: high in {high} of {reads} reads; IO5..IO7 low");

        link.WriteOne(H.Mode, (ulong)Mode.IC);
        Console.WriteLine($"{(errors == 0 ? "ALL PASS" : "FAILED")}: outside world, {errors} failures");
        return errors == 0 ? 0 : 1;
    }
}

/// <summary>The stream (design 4.11): a manual OP at 40 kS/s, every sample against the model, nothing lost.</summary>
static class StreamCheck
{
    public static int Run(BoardLink link, BoardInfo info)
    {
        if (!info.CanStream)
        {
            Console.WriteLine($"FAIL the board does not stream (wrapper {info.WrapperVersion:X8}, firmware {info.FirmwareText})");
            return 1;
        }
        int errors = 0;
        foreach (var title in new[] { "Lorenz attractor", "Harmonic oscillator", "Low-pass filter (signal generator)" })
        {
            var doc = ExampleLibrary.All.First(x => x.Title == title).Build();
            var t = PanelCompiler.Build(doc).Table!;
            long d = Math.Max(1, (long)Math.Ceiling(t.Formats.FrameRate / H.StreamMaxRate));
            int[] slots = [.. Enumerable.Range(0, 4).Select(c => doc.Scope.Channels[c] is { } n && t.HasSlot(n) ? t.SlotOf(n) : 0)];

            // the board: load in IC, start the stream, OP for 3 s, HOLD, everything read
            link.ResetEngine();
            var w = new List<HardwareWrite>();
            w.AddRange(H.Load(t, 0));
            w.AddRange(H.InitialValues(t));
            w.Add(new(H.ClearStates, 0xFFFFF));
            w.Add(new(H.Bank, 0));
            w.Add(new(H.CaptureSlots, (ulong)(uint)slots[0] | (ulong)(uint)slots[1] << 8 | (ulong)(uint)slots[2] << 16 | (ulong)(uint)slots[3] << 24));
            w.Add(new(H.Period, (ulong)H.PeriodClocks(t)));
            link.WriteAll(w);
            Thread.Sleep(50);
            link.StreamStart(d);
            link.WriteOne(H.Mode, (ulong)Mode.OP);
            var got = new List<short[]>();
            int lost = 0;
            void Take(StreamBatch b)
            {
                lost = Math.Max(lost, b.LostInFifo + b.LostInRing);
                for (int i = 0; i < b.Count; i++)
                    got.Add([b.A[i], b.B[i], b.C[i], b.D[i]]);
            }
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed.TotalSeconds < 3)
            {
                Take(link.StreamRead());
                Thread.Sleep(20);
            }
            link.WriteOne(H.Mode, (ulong)Mode.HOLD);
            Thread.Sleep(50);
            StreamBatch last;
            do Take(last = link.StreamRead()); while (last.Count > 0);
            long frames = link.ReadRanges([(H.ReadStatus, 3)])[2];
            link.StreamStart(0);

            // the model: the same frames
            var e = new AnalogComputer.Engine.Engine(t, Integration.SemiImplicit);
            e.Step(100);
            e.SetMode(Mode.OP);
            long expected = (frames - 1) / d + 1;
            int bad = 0;
            for (int i = 0; i < Math.Min(got.Count, expected); i++)
            {
                e.Step(i == 0 ? 1 : d);
                for (int c = 0; c < 4; c++)
                    if (doc.Scope.Channels[c] is not null && got[i][c] != H.StreamCode((int)(uint)e.RawValue(slots[c])))
                    {
                        if (bad++ < 3)
                            Console.WriteLine($"  {title}: sample {i} channel {c}: {got[i][c]}, model {H.StreamCode((int)(uint)e.RawValue(slots[c]))}");
                    }
            }
            bool ok = got.Count == expected && lost == 0 && bad == 0;
            errors += ok ? 0 : 1;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{(ok ? "PASS" : "FAIL")} {title,-40} {got.Count:N0} samples every {d} frames ({frames:N0} OP frames, model {expected:N0}), " +
                $"{got.Count * 8 / 3.0 / 1024:0} KB/s, {lost} lost, {bad} differ"));
        }
        Console.WriteLine($"{(errors == 0 ? "ALL PASS" : "FAILED")}: stream check, {errors} failures");
        return errors == 0 ? 0 : 1;
    }
}

/// <summary>The startup patch (design 4.11): stored, read back, run as at power-up, then the flash as before.</summary>
static class PatchCheck
{
    public static int Run(BoardLink link, BoardInfo info)
    {
        if (!info.CanStorePatch)
        {
            Console.WriteLine($"FAIL firmware {info.FirmwareText} keeps no startup patch");
            return 1;
        }
        int errors = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
            errors += ok ? 0 : 1;
        }
        var before = link.ReadStartupPatchInfo();
        Console.WriteLine($"the flash holds {(before.Stored ? $"a startup patch, {before.Length / 10} writes, CRC-32 {before.Crc:X8}" : "no startup patch")}");

        var doc = ExampleLibrary.All.First(x => x.Title == "Lorenz attractor").Build();
        var run = new RunSettings { IcSeconds = 0.01, OpSeconds = 0.5, Mode = RunMode.Repetitive };
        var (writes, error) = StartupPatch.Build(doc, RunMode.Repetitive, run, Mode.IC);
        Check(writes is not null, $"Lorenz attractor in REP as a startup patch: {writes?.Count ?? 0} writes {error}");
        if (writes is null)
            return 1;
        var records = new byte[10 * writes.Count];
        for (int i = 0; i < writes.Count; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(records.AsSpan(10 * i), (ushort)writes[i].Address);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(records.AsSpan(10 * i + 2), writes[i].Data);
        }
        var watch = Stopwatch.StartNew();
        link.StoreStartupPatch(writes);
        var stored = link.ReadStartupPatchInfo();
        Check(stored.Stored && stored.Length == records.Length && stored.Crc == BoardLink.Crc32(records),
            $"stored and verified in {watch.Elapsed.TotalSeconds:0.0} s: {stored.Length} bytes, CRC-32 {stored.Crc:X8} (sent {BoardLink.Crc32(records):X8})");

        // as at power-up: an engine reset, then the flash's writes; the engine runs REP on its own
        link.ResetEngine();
        link.RunStartupPatch();
        Thread.Sleep(300);
        var s0 = link.ReadRanges([(H.ReadStatus, 3)]);
        var codes = new List<uint>();
        bool sawOp = false, sawIc = false;
        for (int k = 0; k < 40; k++)
        {
            var r = link.ReadRanges([(H.ReadStatus, 3), (H.ReadDac, 1)]);
            sawOp |= (Mode)(r[0] & 3) == Mode.OP;
            sawIc |= (Mode)(r[0] & 3) == Mode.IC;
            codes.Add(r[3] & 0xFFFF);
            Thread.Sleep(25);
        }
        var s1 = link.ReadRanges([(H.ReadStatus, 3)]);
        double rate = (s1[1] - s0[1]) / 1.0;   // frames over about 1 s
        Check(sawOp && rate > 5e5, $"the stored patch runs: frames advance ({(s1[1] - s0[1]):N0} in about 1 s), OP {(sawOp ? "seen" : "not seen")}, IC {(sawIc ? "seen" : "not seen")}");
        Check(codes.Max() - codes.Min() > 5000, $"output A (Lorenz X) moves: codes {codes.Min()}..{codes.Max()} in 40 reads");

        if (!before.Stored)
        {
            link.ClearStartupPatch();
            Check(!link.ReadStartupPatchInfo().Stored, "cleared again: the flash holds no startup patch, as before");
        }
        else
            Console.WriteLine("note: the flash held a startup patch before; it is now this check's Lorenz patch");
        link.ResetEngine();
        Console.WriteLine($"{(errors == 0 ? "ALL PASS" : "FAILED")}: startup patch check, {errors} failures");
        return errors == 0 ? 0 : 1;
    }
}

/// <summary>
/// The board support package (design 6.11): the LED codes, then the switches and buttons by hand. Each key
/// is mapped into a slot, and one LED colour shows that same slot, so the board lights up by itself.
/// </summary>
static class KeysCheck
{
    public static int Run(BoardLink link, BoardInfo info, double seconds)
    {
        var profile = info.Profile;
        bool serial = profile.Engine == EngineKind.Serial;
        if (!serial && info.WrapperVersion < H.BoardSupportVersion)
        {
            Console.WriteLine($"FAIL the board's wrapper {info.WrapperVersion:X8} has no board support (needs {H.BoardSupportVersion:X8})");
            return 1;
        }
        int errors = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
            errors += ok ? 0 : 1;
        }
        // the Arty: SW0, SW1, BTN0..BTN3 and six colours; the MAX1000: its button (BTN0, printed USER) and LED0..LED7
        string[] keys = serial ? ["BTN0"] : ["SW0", "SW1", "BTN0", "BTN1", "BTN2", "BTN3"];
        string[] colours = serial ? [.. Enumerable.Range(0, 8).Select(i => $"LED{i}")] : ["LD4 red", "LD4 green", "LD4 blue", "LD5 red", "LD5 green", "LD5 blue"];
        int nk = keys.Length, nc = colours.Length;
        int negative = serial ? -1 : 1;                 // SW1 with off value -1

        // the keys as SIM's elements, each into a summer (a slot each); A0.. as host-written value slots, one for each colour
        var doc = new PanelDocument { Profile = profile };
        for (int k = 0; k < nk; k++)
        {
            doc.Add(keys[k].StartsWith("SW", StringComparison.Ordinal) ? ElementType.Switch : ElementType.Button, 0, 60 * k, keys[k]);
            doc.Add(ElementType.Summer, 150, 60 * k, $"S{k + 1}");
            doc.Connect(keys[k], $"S{k + 1}", "in1");
        }
        for (int j = 0; j < nc; j++)
        {
            doc.Add(ElementType.Input, 300, 60 * j);
            doc.Add(ElementType.Summer, 450, 60 * j, $"S{nk + j + 1}");
            doc.Connect($"A{j}", $"S{nk + j + 1}", "in1");
        }
        var t = PanelCompiler.Build(doc).Table!;
        int[] keySlot = [.. keys.Select(t.SlotOf)];
        int[] valSlot = [.. Enumerable.Range(0, nc).Select(n => t.SlotOf($"A{n}"))];

        link.ResetEngine();
        var w = new List<HardwareWrite>();
        w.AddRange(profile.Load(t, 0));
        w.AddRange(H.InitialValues(t));
        w.Add(new(H.ClearStates, 0xFFFFF));
        w.Add(new(H.Bank, 0));
        w.Add(new(H.Period, (ulong)profile.PeriodClocks(t)));
        for (int k = 0; k < nk; k++)
            w.Add(new(H.KeyMap + k, H.KeyWord(keySlot[k], true, k == negative)));
        for (int j = 0; j < nc; j++)
            w.Add(new(H.LedMap + j, H.LedWord(valSlot[j], true)));
        w.Add(new(H.Mode, (ulong)Mode.IC));
        link.WriteAll(w);
        Thread.Sleep(100);

        // the maps read back; each key's slot holds +1 or its off value, as its pin says
        var km = link.ReadBlock(H.KeyMap, nk);
        for (int k = 0; k < nk; k++)
        {
            bool on = (km[k] >> 16 & 1) != 0;
            int value = (int)(uint)link.ReadOne(H.ReadValue + keySlot[k]);
            int expect = on ? 1 << 30 : k == negative ? -(1 << 30) : 0;
            Check((km[k] & 0x3FF) == H.KeyWord(keySlot[k], true, k == negative) && value == expect,
                $"{keys[k]}: map {km[k] & 0x3FF:X3}, now {(on ? "on" : "off")}, slot {value / (double)(1 << 30):+0.00;-0.00;0}");
        }

        // each colour in turn: full, then half; its code and a look at the board
        for (int j = 0; j < nc; j++)
        {
            foreach (int v in new[] { 1 << 30, 1 << 29 })
            {
                var lw = new List<HardwareWrite>();
                for (int n = 0; n < nc; n++)
                    lw.Add(new(H.Value + valSlot[n], (ulong)(uint)(n == j ? v : 0)));
                link.WriteAll(lw);
                Thread.Sleep(v == 1 << 30 ? 900 : 600);
                var codes = link.ReadBlock(H.LedMap, nc);
                bool ok = Enumerable.Range(0, nc).All(n => (int)(codes[n] >> 16) == (n == j ? profile.LedCode(v) : 0));
                Check(ok, $"{colours[j]} {(v == 1 << 30 ? "full" : "half")}: code {codes[j] >> 16:X4}, the others dark");
            }
        }
        link.WriteAll([.. Enumerable.Range(0, nc).Select(n => new HardwareWrite(H.Value + valSlot[n], 0))]);

        // by hand: every key lights one colour by itself (the LED shows the key's own slot)
        for (int j = 0; j < nk; j++)
            link.WriteOne(H.LedMap + j, H.LedWord(keySlot[j], true));
        for (int k = 0; k < nk; k++)
            link.WriteOne(H.KeyMap + k, H.KeyWord(keySlot[k], true, false));
        Console.WriteLine();
        if (serial)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"now press and release the button USER at least once ({seconds:0} s):"));
            Console.WriteLine("  USER = LED0");
        }
        else
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"now flip SW0, SW1 and press BTN0..BTN3, each at least once ({seconds:0} s):"));
            Console.WriteLine("  SW0 = LD4 red, SW1 = LD4 green, BTN0 = LD4 blue, BTN1 = LD5 red, BTN2 = LD5 green, BTN3 = LD5 blue");
        }
        var seenOn = new bool[nk];
        var seenOff = new bool[nk];
        var last = new bool?[nk];
        bool agree = true;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed.TotalSeconds < seconds && !seenOn.Zip(seenOff).All(x => x.First && x.Second))
        {
            var m = link.ReadBlock(H.KeyMap, nk);
            var l = link.ReadBlock(H.LedMap, nk);
            for (int k = 0; k < nk; k++)
            {
                bool on = (m[k] >> 16 & 1) != 0;
                (on ? seenOn : seenOff)[k] = true;
                if (last[k] != on)
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {watch.Elapsed.TotalSeconds,5:0.0} s  {BoardSupport.Label(keys[k], profile),-4} {(on ? "on" : "off")}"));
                last[k] = on;
                // the LED follows within a refresh: compare once the key has stayed put for a read
                if (m[k] == link.ReadOne(H.KeyMap + k) && (l[k] >> 16 == 0xFFFF) != on && (link.ReadOne(H.LedMap + k) >> 16 == 0xFFFF) != on)
                    agree = false;
            }
            Thread.Sleep(20);
        }
        for (int k = 0; k < nk; k++)
            Check(seenOn[k] && seenOff[k], $"{BoardSupport.Label(keys[k], profile)}: seen {(seenOn[k] && seenOff[k] ? "on and off" : seenOn[k] ? "on only" : "off only")}");
        Check(agree, "the LEDs followed the keys");

        for (int j = 0; j < nc; j++)
            link.WriteOne(H.LedMap + j, 0);
        for (int k = 0; k < nk; k++)
            link.WriteOne(H.KeyMap + k, 0);
        link.ResetEngine();
        Console.WriteLine($"{(errors == 0 ? "ALL PASS" : "FAILED")}: switches, buttons and LEDs, {errors} failures");
        return errors == 0 ? 0 : 1;
    }
}