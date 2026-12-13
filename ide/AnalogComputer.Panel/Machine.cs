using AnalogComputer.Engine;

namespace AnalogComputer.Panel;

/// <summary>
/// What the IDE drives: the offline SIM (<see cref="Simulator"/>) or the board (<see cref="Board"/>).
/// Both take the panel as it is, switch modes and publish snapshots for the display; neither makes
/// the IDE wait.
/// </summary>
public interface IMachine : IDisposable
{
    /// <summary>"SIM", or the board and its port.</summary>
    string Name { get; }

    /// <summary>The newest snapshot for the display (null until the first one).</summary>
    Snapshot? Latest { get; }

    /// <summary>Why the panel cannot run now (null: it runs). The machine keeps the last patch that worked.</summary>
    string? Error { get; }

    /// <summary>The newest table built from the panel.</summary>
    Table? Table { get; }

    /// <summary>The last command the machine could not carry out (null: none).</summary>
    string? Fault { get; }

    void Apply(PanelDocument doc);
    void IC();
    void OP();
    void Hold();
    void Repetitive(RunSettings settings);
    void Single(RunSettings settings);
}
