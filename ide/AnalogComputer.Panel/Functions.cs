using AnalogComputer.Engine;

namespace AnalogComputer.Panel;

/// <summary>The curves a function generator can be set to, over x = -1 .. +1.</summary>
public static class Functions
{
    public static IReadOnlyList<FunctionTable> All { get; } =
    [
        FunctionTable.From("sin(πx)", x => Math.Sin(Math.PI * x)),
        FunctionTable.From("cos(πx)", x => Math.Cos(Math.PI * x)),
        FunctionTable.From("x²", x => x * x),
        FunctionTable.From("|x|", Math.Abs),
        FunctionTable.From("√|x|", x => Math.Sqrt(Math.Abs(x))),
        FunctionTable.From("x³", x => x * x * x),
        FunctionTable.From("tanh(3x)", x => Math.Tanh(3 * x)),
        FunctionTable.From("dead zone ±0.2", x => Math.Abs(x) <= 0.2 ? 0 : x - Math.Sign(x) * 0.2),
        FunctionTable.From("limiter ±0.5", x => Math.Clamp(x, -0.5, 0.5)),
        FunctionTable.From("diode (x > 0)", x => Math.Max(0, x)),
        FunctionTable.From("exp(x)/e", x => Math.Exp(x - 1)),
    ];

    public static FunctionTable Get(string? name) =>
        All.FirstOrDefault(f => f.Name == name) ?? throw new PatchException($"no function {name}");
}
