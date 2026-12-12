using RemotePlay;
using Xunit;

public class DeadZoneTests
{
    [Fact]
    public void Stick_InsideZone_IsZero() =>
        Assert.Equal(((short)0, (short)0), DeadZone.Stick(2000, 2000, 10));

    [Fact]
    public void Stick_ZeroPercent_IsUntouched() =>
        Assert.Equal(((short)1234, (short)-4321), DeadZone.Stick(1234, -4321, 0));

    [Fact]
    public void Stick_FullTravel_StaysFull()
    {
        (short x, short y) = DeadZone.Stick(short.MaxValue, 0, 20);
        Assert.Equal(short.MaxValue, x);
        Assert.Equal(0, y);
    }

    [Fact]
    public void Stick_HalfTravel_IsRescaled()
    {
        (short x, _) = DeadZone.Stick(16384, 0, 10);
        Assert.InRange(x, 14500, 14650);
    }

    [Fact]
    public void Stick_JustOutsideZone_StartsFromZero()
    {
        (short x, _) = DeadZone.Stick(3300, 0, 10);
        Assert.InRange(x, 0, 40);
    }

    [Fact]
    public void Stick_Negative_KeepsDirection()
    {
        (short x, short y) = DeadZone.Stick(-16384, 16384, 10);
        Assert.True(x < 0 && y > 0);
    }

    [Fact]
    public void Trigger_InsideZone_IsZero() => Assert.Equal(0, DeadZone.Trigger(20, 10));

    [Fact]
    public void Trigger_Full_StaysFull() => Assert.Equal(255, DeadZone.Trigger(255, 30));

    [Fact]
    public void Apply_None_ReturnsSamePad()
    {
        var pad = new PadState(0x1000, 10, 20, 100, -100, 5, 5);
        Assert.Equal(pad, DeadZone.None.Apply(pad));
    }

    [Fact]
    public void Apply_KeepsButtonsAndZeroesNoise()
    {
        var pad = new PadState(0x1000, 5, 255, 800, -800, short.MaxValue, 0);
        PadState result = new DeadZone(10, 10, 10).Apply(pad);
        Assert.Equal(0x1000, result.Buttons);
        Assert.Equal((short)0, result.LX);
        Assert.Equal((short)0, result.LY);
        Assert.Equal(0, result.LT);
        Assert.Equal(255, result.RT);
        Assert.Equal(short.MaxValue, result.RX);
    }
}
