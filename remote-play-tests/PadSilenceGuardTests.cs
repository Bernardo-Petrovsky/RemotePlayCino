using System.Diagnostics;
using RemotePlay;
using Xunit;

public class PadSilenceGuardTests
{
    [Fact]
    public void RepeatedReportsExtendDeadlineAndRearmAfterRecovery()
    {
        var guard = new PadSilenceGuard();
        long ticks = Stopwatch.Frequency;
        Assert.False(guard.Expired(0));
        guard.Report(0);
        guard.Report(ticks / 10);
        Assert.False(guard.Expired(ticks / 5));
        Assert.True(guard.Expired(ticks * 27 / 100));
        Assert.False(guard.Expired(ticks));
        guard.Report(ticks);
        Assert.True(guard.Expired(2 * ticks));
    }
}
