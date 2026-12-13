using H = AnalogComputer.Engine.HardwareImage;

namespace AnalogComputer.Engine.Tests;

/// <summary>The wrapper's arithmetic for the outside world (design 4.10), as fanacom_top.v does it.</summary>
public class OutsideWorldTests
{
    [Fact]
    public void DacCodesSpanMinusToPlusOnePointTwoFive()
    {
        Assert.Equal(32768, H.DacCode(0));
        Assert.Equal(32768 + 26240, H.DacCode(1 << 30));      // +1 MU: 0.80078 of the half range
        Assert.Equal(32768 - 26240, H.DacCode(-(1 << 30)));
        Assert.Equal(65535, H.DacCode(int.MaxValue));          // clamped at the ends
        Assert.Equal(1, H.DacCode(int.MinValue));
    }

    [Fact]
    public void InputResultsBecomeQ230AroundTheZeroCode()
    {
        Assert.Equal(0, H.InputValue(0x8000));
        Assert.Equal((0x3123 - 0x8000) * 32768L, H.InputValue(0x3123));
        Assert.Equal(-40960 * 32768L, H.InputValue(0x1123, 0xFFFF));   // clamped at -1.25 MU
        Assert.Equal(1L << 30, H.InputValue(0x8000 + 32768));          // full scale is +1 MU
    }

    [Fact]
    public void MapWordsCarrySlotSwitchAndZero()
    {
        Assert.Equal(0x8000_0105UL, H.InputWord(5, true));
        Assert.Equal(0x0000_0007UL, H.PinWord(7, false));
    }
}
