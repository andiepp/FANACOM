using AnalogComputer.Engine;

namespace AnalogComputer.Panel;

/// <summary>
/// The board support package (design 6.11): the Arty Z7-20's slide switches SW0/SW1, push buttons
/// BTN0..BTN3 and RGB LEDs LD4/LD5 as elements of the patch. A switch or button gives +1 MU when on or
/// pressed, otherwise its off value (0 or −1); an LED's colours shine with their inputs, 0 … 1 MU.
/// </summary>
public static class BoardSupport
{
    /// <summary>The board's name, as the rack's fixed field shows it.</summary>
    public const string BoardName = "ARTY Z7";

    public static readonly string[] Colours = ["r", "g", "b"];

    /// <summary>True for the switches and buttons: sources whose value the user (or the board) sets.</summary>
    public static bool IsKey(ElementKind kind) => kind is ElementKind.Switch or ElementKind.Button;

    /// <summary>True for the board's own elements, which sit in the rack's fixed row.</summary>
    public static bool IsBoard(ElementKind kind) => kind is ElementKind.Switch or ElementKind.Button or ElementKind.Led;

    /// <summary>A switch's or button's value: +1 MU on, else its off value.</summary>
    public static double KeyValue(PanelElement e) => e.Setting > 0 ? 1 : e.OffValue < 0 ? -1 : 0;

    /// <summary>The wrapper's index of a switch or button: SW0, SW1, BTN0..BTN3 → 0..5.</summary>
    public static int KeyIndex(PanelElement e) => e.Kind == ElementKind.Switch ? e.Number : 2 + e.Number;

    /// <summary>The wrapper's index of an LED colour: LD4 r, g, b, LD5 r, g, b → 0..5.</summary>
    public static int ColourIndex(PanelElement led, string colour) => (led.Number - 4) * 3 + Array.IndexOf(Colours, colour);

    /// <summary>The values a patch's switches and buttons give now (SIM, and a board without the package).</summary>
    public static (string Name, double Value)[] KeyValues(PanelDocument doc) =>
        [.. doc.Elements.Where(e => IsKey(e.Kind)).Select(e => (e.Name, KeyValue(e)))];

    /// <summary>The wrapper's key and LED maps for a patch (a board with the package): every key and colour, unused ones off.</summary>
    public static List<HardwareWrite> MapWrites(PanelDocument doc, Table table)
    {
        var w = new List<HardwareWrite>();
        var keys = doc.Elements.Where(e => IsKey(e.Kind)).ToList();
        for (int k = 0; k < HardwareImage.Keys; k++)
            w.Add(new(HardwareImage.KeyMap + k, keys.FirstOrDefault(e => KeyIndex(e) == k) is { } key && table.HasSlot(key.Name)
                ? HardwareImage.KeyWord(table.SlotOf(key.Name), true, key.OffValue < 0) : 0));
        var colours = doc.Wires.Where(x => doc.Find(x.To) is { Kind: ElementKind.Led }).ToList();
        for (int j = 0; j < HardwareImage.LedColours; j++)
            w.Add(new(HardwareImage.LedMap + j, colours.FirstOrDefault(x => ColourIndex(doc[x.To], x.Port) == j) is { } c && table.HasSlot(c.From)
                ? HardwareImage.LedWord(table.SlotOf(c.From), true) : 0));
        return w;
    }
}
