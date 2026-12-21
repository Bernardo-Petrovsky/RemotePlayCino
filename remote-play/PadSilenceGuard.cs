using System.Diagnostics;

namespace RemotePlay;

// Caller serializes reports, revocation and expiry on GuestSession.Gate.
internal sealed class PadSilenceGuard
{
    private long? lastReport;
    internal static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(160);

    internal void Report(long now) => lastReport = now;
    internal bool Expired(long now)
    {
        if (lastReport is not long last || Stopwatch.GetElapsedTime(last, now) < Limit)
            return false;
        lastReport = null;
        return true;
    }
}
