using RemotePlay;
using Xunit;

public class RumbleGovernorTests
{
    private readonly List<(byte, byte)> applied = [];
    private long now;

    private RumbleGovernor Create() => new((l, r) => applied.Add((l, r)), TimeSpan.FromSeconds(2), () => now);

    [Fact]
    public void Update_AppliesImmediately()
    {
        Create().Update(100, 50);
        Assert.Equal(new (byte, byte)[] { ((byte)100, (byte)50) }, applied);
    }

    [Fact]
    public void Tick_StopsAfterTimeout_Once()
    {
        var governor = Create();
        governor.Update(100, 50);
        now = 2001;
        governor.Tick();
        governor.Tick();
        Assert.Equal(new (byte, byte)[] { ((byte)100, (byte)50), ((byte)0, (byte)0) }, applied);
    }

    [Fact]
    public void Update_RefreshesTimeout()
    {
        var governor = Create();
        governor.Update(100, 50);
        now = 1500;
        governor.Update(100, 50);
        now = 2500;
        governor.Tick();
        Assert.Equal(new (byte, byte)[] { ((byte)100, (byte)50), ((byte)100, (byte)50) }, applied);
    }

    [Fact]
    public void Heartbeat_ReappliesBeforeMotorLeaseExpires()
    {
        var governor = Create();
        governor.Update(100, 50);
        now = 100;
        governor.Update(100, 50);
        Assert.Single(applied);
        now = 500;
        governor.Update(100, 50);
        Assert.Equal(2, applied.Count);
        Assert.True(now < RumbleGovernor.MotorLeaseMs);
    }

    [Fact]
    public void SelectingAnotherController_StopsOriginalMotor()
    {
        using var inputs = new ControllerInput();
        using var first = new TestController("first");
        using var second = new TestController("second");
        inputs.Select(first);
        inputs.Rumble(90, 30);
        inputs.Select(second);
        inputs.Rumble(20, 10);
        inputs.Select(null);

        Assert.Equal(new (byte, byte)[] { (90, 30), (0, 0) }, first.Calls);
        Assert.Equal(new (byte, byte)[] { (20, 10), (0, 0) }, second.Calls);
    }

    private sealed class TestController(string key) : ControllerDevice(key, key, false, -1)
    {
        internal List<(byte, byte)> Calls { get; } = [];
        internal override PadState? Poll() => null;
        internal override void Rumble(byte left, byte right) => Calls.Add((left, right));
        protected override void Dispose(bool disposing) { }
    }

    [Fact]
    public void Zero_DoesNotStopTwice()
    {
        var governor = Create();
        governor.Update(100, 50);
        governor.Update(0, 0);
        now = 5000;
        governor.Tick();
        Assert.Equal(new (byte, byte)[] { ((byte)100, (byte)50), ((byte)0, (byte)0) }, applied);
    }

    [Fact]
    public void Zero_WhenIdle_AppliesNothing()
    {
        Create().Update(0, 0);
        Assert.Empty(applied);
    }
}
