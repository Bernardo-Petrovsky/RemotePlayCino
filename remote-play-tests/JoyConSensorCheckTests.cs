using Xunit;

namespace RemotePlay.Tests;

public class JoyConSensorCheckTests
{
    [Fact]
    public void NeedsAllSixStableOrientationsAndGyroscopeMovement()
    {
        var check = new JoyConSensorCheck();
        MotionSample[] directions =
        [
            new(0, 0, 0, 8192, 0, 0), new(0, 0, 0, -8192, 0, 0),
            new(0, 0, 0, 0, 8192, 0), new(0, 0, 0, 0, -8192, 0),
            new(0, 0, 0, 0, 0, 8192), new(0, 0, 0, 0, 0, -8192)
        ];
        int elapsed = 0;
        foreach (var (sample, index) in directions.Select((sample, index) => (sample, index)))
        {
            Assert.Equal(index, JoyConSensorCheck.GravityDirection(sample));
            for (int i = 0; i < 4; i++, elapsed += 125)
                check.Observe(sample, TimeSpan.FromMilliseconds(elapsed));
        }
        Assert.Empty(check.Remaining);
        Assert.False(check.Complete);
        check.Observe(new MotionSample(0, 320, 0, 0, 0, 8192), TimeSpan.FromMilliseconds(elapsed));
        Assert.True(check.Complete);
    }

    [Fact]
    public void RejectsInvalidGravityAndAnInterruptedHold()
    {
        Assert.Equal(-1, JoyConSensorCheck.GravityDirection(default));
        Assert.Equal(-1, JoyConSensorCheck.GravityDirection(new(0, 0, 0, 5800, 5800, 0)));
        Assert.Equal(-1, JoyConSensorCheck.GravityDirection(new(0, 0, 0, 0, 0, 16384)));
        var check = new JoyConSensorCheck();
        var onSide = new MotionSample(0, 0, 0, 8192, 0, 0);
        check.Observe(onSide, TimeSpan.Zero);
        check.Observe(onSide, TimeSpan.FromMilliseconds(125));
        check.Observe(null, TimeSpan.FromMilliseconds(250));
        check.Observe(onSide, TimeSpan.FromMilliseconds(375));
        Assert.Contains("X+", check.Remaining);
    }
}
