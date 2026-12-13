using AnalogComputer.Engine;

namespace AnalogComputer.Engine.Tests;

internal static class TestExtensions
{
    /// <summary>As on the machine: one IC frame (initial conditions), then OP.</summary>
    public static Engine Started(this Engine e)
    {
        e.SetMode(Mode.IC);
        e.Step();
        e.SetMode(Mode.OP);
        return e;
    }
}
