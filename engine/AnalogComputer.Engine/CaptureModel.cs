namespace AnalogComputer.Engine;

/// <summary>
/// The engine's capture unit (design 4.6), bit for bit: four channels, each a value slot, sampled after
/// OP frames. Armed by the host, it starts at the next run start, at the next OP frame, or when channel
/// A rises through zero (with a timeout); then it takes a sample every <see cref="Decimation"/> OP
/// frames, the starting frame first, until <see cref="Length"/> samples are in.
/// </summary>
public sealed class CaptureModel
{
    public const int Off = 0, Armed = 1, Running = 2, Done = 3;
    public const int AtRunStart = 1, AtNextFrame = 2, OnRisingA = 3;

    public int[] Slots { get; } = new int[4];
    public long Decimation { get; set; } = 1;
    public int Length { get; set; } = 1;
    public long Timeout { get; set; }
    public int Mode { get; private set; }
    public int State { get; private set; }
    public int Count { get; private set; }
    public long TriggerRunFrames { get; private set; }

    /// <summary>Mode 3: the timeout started the capture, not channel A.</summary>
    public bool TimedOut { get; private set; }
    public uint[][] Data { get; } = [.. Enumerable.Range(0, 4).Select(_ => new uint[HardwareImage.CaptureSamples])];

    private long phase, waited, previousA;
    private bool previousValid;

    /// <summary>The slots as one word (HardwareImage.CaptureSlots).</summary>
    public long SlotWord => (long)(byte)Slots[0] | (long)(byte)Slots[1] << 8 | (long)(byte)Slots[2] << 16 | (long)(byte)Slots[3] << 24;

    public void Arm(int mode)
    {
        Mode = mode;
        State = mode == Off ? Off : Armed;
        Count = 0;
        waited = 0;
        TimedOut = false;
    }

    /// <summary>Called after every frame of the engine, as the hardware does at the frame's end.</summary>
    public void AfterFrame(Engine e)
    {
        if (e.Mode != AnalogComputer.Engine.Mode.OP)
            return;
        var v = new long[4];
        for (int c = 0; c < 4; c++)
            v[c] = (int)(uint)e.RawValue(Slots[c]);      // the 32-bit slot, signed
        if (State == Armed)
        {
            bool edge = previousValid && previousA < 0 && v[0] >= 0;
            bool timeout = Timeout != 0 && waited >= Timeout;
            bool trigger = Mode switch
            {
                AtRunStart => e.RunFrames == 1,
                AtNextFrame => true,
                OnRisingA => edge || timeout,
                _ => false,
            };
            if (trigger)
            {
                State = Running;
                phase = 0;
                Count = 0;
                TriggerRunFrames = e.RunFrames;
                TimedOut = Mode == OnRisingA && !edge;
            }
            else
            {
                waited++;
            }
        }
        if (State == Running)
        {
            if (phase == 0)
            {
                for (int c = 0; c < 4; c++)
                    Data[c][Count] = (uint)v[c];
                Count++;
                if (Count == Length)
                    State = Done;
            }
            phase = phase + 1 == Decimation ? 0 : phase + 1;
        }
        previousA = v[0];
        previousValid = true;
    }
}
