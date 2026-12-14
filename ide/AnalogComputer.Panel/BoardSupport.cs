using AnalogComputer.Engine;

namespace AnalogComputer.Panel;

/// <summary>
/// The board support package (design 6.11): a board's own switches, buttons and LEDs as elements of the
/// patch. On the Arty Z7-20 the slide switches SW0/SW1, push buttons BTN0..BTN3 and RGB LEDs LD4/LD5; on
/// the MAX1000 (design 4.12) its button USER (BTN0 in the patch, so a patch's button works on both boards)
/// and its LEDs LED0..LED7, one colour each. A switch or button gives +1 MU when on or pressed, otherwise
/// its off value (0 or −1); an LED's colours shine with their inputs, 0 … 1 MU.
/// </summary>
public static class BoardSupport
{
    /// <summary>The board's name, as the rack's fixed field shows it.</summary>
    public static string BoardName(BoardProfile profile) => profile.Engine == EngineKind.Serial ? "MAX1000" : "ARTY Z7";

    /// <summary>The Arty's board field (the default profile).</summary>
    public static string BoardName() => BoardName(BoardProfile.ArtyZ7);

    public static readonly string[] Colours = ["r", "g", "b"];

    /// <summary>True for the switches and buttons: sources whose value the user (or the board) sets.</summary>
    public static bool IsKey(ElementKind kind) => kind is ElementKind.Switch or ElementKind.Button;

    /// <summary>True for the LEDs: an RGB LED's colours or a one-colour LED, sinks without an output.</summary>
    public static bool IsLight(ElementKind kind) => kind is ElementKind.Led or ElementKind.Lamp;

    /// <summary>True for the board's own elements, which sit in the rack's fixed row.</summary>
    public static bool IsBoard(ElementKind kind) => IsKey(kind) || IsLight(kind);

    /// <summary>A switch's or button's value: +1 MU on, else its off value.</summary>
    public static double KeyValue(PanelElement e) => e.Setting > 0 ? 1 : e.OffValue < 0 ? -1 : 0;

    /// <summary>The board's index of a switch or button: on the Arty SW0, SW1, BTN0..BTN3 → 0..5; on the MAX1000 BTN0 (USER) → 0.</summary>
    public static int KeyIndex(PanelElement e, BoardProfile profile) =>
        e.Kind == ElementKind.Switch ? e.Number : profile.Capacity.Switches + e.Number;

    public static int KeyIndex(PanelElement e) => KeyIndex(e, BoardProfile.ArtyZ7);

    /// <summary>The board's index of an LED colour: LD4 r, g, b, LD5 r, g, b → 0..5; LED0..LED7 → 0..7.</summary>
    public static int ColourIndex(PanelElement led, string colour) =>
        led.Kind == ElementKind.Lamp ? led.Number : (led.Number - 4) * 3 + Array.IndexOf(Colours, colour);

    /// <summary>The name the board prints beside an element: the MAX1000's button is USER.</summary>
    public static string Label(string name, BoardProfile profile) =>
        profile.Engine == EngineKind.Serial && name == "BTN0" ? "USER" : name;

    /// <summary>The values a patch's switches and buttons give now (SIM, and a board without the package).</summary>
    public static (string Name, double Value)[] KeyValues(PanelDocument doc) =>
        [.. doc.Elements.Where(e => IsKey(e.Kind)).Select(e => (e.Name, KeyValue(e)))];

    /// <summary>The board's key and LED maps for a patch (a board with the package): every key and colour, unused ones off.</summary>
    public static List<HardwareWrite> MapWrites(PanelDocument doc, Table table, BoardProfile profile)
    {
        var w = new List<HardwareWrite>();
        var keys = doc.Elements.Where(e => IsKey(e.Kind)).ToList();
        for (int k = 0; k < profile.KeyMaps; k++)
            w.Add(new(HardwareImage.KeyMap + k, keys.FirstOrDefault(e => KeyIndex(e, profile) == k) is { } key && table.HasSlot(key.Name)
                ? HardwareImage.KeyWord(table.SlotOf(key.Name), true, key.OffValue < 0) : 0));
        var colours = doc.Wires.Where(x => doc.Find(x.To) is { } t && IsLight(t.Kind)).ToList();
        for (int j = 0; j < profile.LedMaps; j++)
            w.Add(new(HardwareImage.LedMap + j, colours.FirstOrDefault(x => ColourIndex(doc[x.To], x.Port) == j) is { } c && table.HasSlot(c.From)
                ? HardwareImage.LedWord(table.SlotOf(c.From), true) : 0));
        return w;
    }

    public static List<HardwareWrite> MapWrites(PanelDocument doc, Table table) => MapWrites(doc, table, BoardProfile.ArtyZ7);

    /// <summary>The MAX1000 accelerometer's axis maps for a patch's axes (name, index 0 X … 2 Z): each axis
    /// in the patch writes its slot, the others are off.</summary>
    public static List<HardwareWrite> AccelMaps(IReadOnlyCollection<(string Name, int Index)> axes, Table table, BoardProfile profile)
    {
        var w = new List<HardwareWrite>();
        for (int k = 0; k < profile.Capacity.Accels; k++)
            w.Add(new(SerialImage.AccelMap + k, axes.FirstOrDefault(a => a.Index == k) is { Name: not null } axis && table.HasSlot(axis.Name)
                ? SerialImage.AccelWord(table.SlotOf(axis.Name), true) : 0));
        return w;
    }
}
