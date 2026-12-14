namespace AnalogComputer.Engine;

/// <summary>How a board's engine works through the table: the Arty's pair stream on two MAC lanes with a
/// scheduler (design 4.8), or the MAX 10's serial engine, one element after the other (design 4.12).</summary>
public enum EngineKind { Parallel, Serial }

/// <summary>
/// A board FANACOM runs on (design 4.12, decision D9): its engine, the machine's size, the frames a patch
/// can get, the engine clock and the capture. The model and SIM follow the profile; the formats are the
/// same on every board, so SIM is bit-exact with each of them.
/// </summary>
/// <param name="Name">The board's name, as the IDE shows it.</param>
/// <param name="Engine">Which engine the board has.</param>
/// <param name="Capacity">The machine: how many elements of each kind.</param>
/// <param name="FrameChoices">The frames a patch can get, shortest first: the IDE takes the first it fits.</param>
/// <param name="ClockHz">The engine's clock.</param>
/// <param name="CaptureSamples">Samples per scope channel in the capture.</param>
/// <param name="MaxSlots">Value slots of the engine.</param>
public sealed record BoardProfile(
    string Name,
    EngineKind Engine,
    Capacity Capacity,
    double[] FrameChoices,
    double ClockHz,
    int CaptureSamples,
    int MaxSlots)
{
    /// <summary>The Digilent Arty Z7-20 (Zynq-7020): the full machine, 1 or 2 µs frames at 200 MHz.</summary>
    public static BoardProfile ArtyZ7 { get; } = new("Arty Z7-20", EngineKind.Parallel, Capacity.Default,
        [1e-6, 2e-6], 200e6, HardwareImage.CaptureSamples, HardwareImage.MaxSlots);

    /// <summary>The Trenz Electronic MAX1000 (MAX 10 10M08): the small machine on the serial engine, 2, 5 or 10 µs at 100 MHz.</summary>
    public static BoardProfile Max1000 { get; } = new("MAX1000", EngineKind.Serial,
        new Capacity(Integrators: 8, Summers: 16, Potentiometers: 32, Multipliers: 2, Functions: 2, Comparators: 2,
                     Inputs: 8, Generators: 2, Switches: 0, Buttons: 1, Leds: 0, Lamps: 8, Accels: 3),
        [2e-6, 5e-6, 10e-6], 100e6, SerialImage.CaptureSamples, SerialImage.MaxSlots);

    /// <summary>The boards FANACOM knows.</summary>
    public static IReadOnlyList<BoardProfile> All { get; } = [ArtyZ7, Max1000];

    /// <summary>The highest generator frequency: 50 kHz, and at most a tenth of the frame rate.</summary>
    public const double MaxGeneratorFrequency = 50_000;

    public static double GeneratorLimit(Formats f) => Math.Min(MaxGeneratorFrequency, Math.Round(f.FrameRate) / 10);

    /// <summary>The frame's clocks, as this board's engine needs them for the table.</summary>
    public int FrameClocks(Table t) => Engine == EngineKind.Serial ? SerialImage.FrameClocks(t) : HardwareImage.FrameClocks(t);

    /// <summary>The clocks of the table's frame: the value of the Period register.</summary>
    public int PeriodClocks(Table t) => (int)Math.Round(t.Formats.FrameSeconds * ClockHz);

    /// <summary>Everything that describes the table, written into a bank (not yet switched to).</summary>
    public List<HardwareWrite> Load(Table t, int bank) =>
        Engine == EngineKind.Serial ? SerialImage.Load(t, bank) : HardwareImage.Load(t, bank);

    /// <summary>New coefficients for the same table in a bank (a turned potentiometer).</summary>
    public List<HardwareWrite> Coefficients(Table t, long[] coefficients, int bank) =>
        Engine == EngineKind.Serial ? SerialImage.Coefficients(t, coefficients, bank) : HardwareImage.Coefficients(t, coefficients, bank);

    /// <summary>The slot kept at 0 for a scope channel that is off.</summary>
    public int ZeroSlot => MaxSlots - 1;

    /// <summary>The integrators and generators the machine has (their units).</summary>
    public int[] Units(Table t) => HardwareImage.Units(t, Capacity.Integrators, Capacity.Generators);

    /// <summary>The board's outside world: analog inputs at InputMap, comparator pins at PinMap, DAC codes at ReadDac.</summary>
    public int AnalogInputs => Capacity.Inputs;
    public int ComparatorPins => Engine == EngineKind.Serial ? 2 : HardwareImage.ComparatorPins;

    /// <summary>The board support package's registers: keys at KeyMap + k, LED maps at LedMap + j.</summary>
    public int KeyMaps => Capacity.Switches + Capacity.Buttons;
    public int LedMaps => Capacity.Leds * 3 + Capacity.Lamps;

    /// <summary>An LED's code as the board reads it back at LedMap ([31:16]): the Arty's 16 bits; the MAX1000
    /// keeps 8 bits (value bits 29:22) and reads them twice, so full is 0xFFFF on both.</summary>
    public int LedCode(int value) => Engine != EngineKind.Serial ? HardwareImage.LedCode(value)
        : value < 0 ? 0 : value >= 1 << 30 ? 0xFFFF : ((value >> 22) & 0xFF) * 0x101;

    public override string ToString() => Name;
}
