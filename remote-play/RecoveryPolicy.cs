namespace RemotePlay;

internal sealed class RecoveryPolicy
{
    internal const int Limit = 10;

    internal static TimeSpan Delay(int attempt)
    {
        if (attempt is < 1 or > Limit) throw new ArgumentOutOfRangeException(nameof(attempt));
        return TimeSpan.FromSeconds(Math.Min(attempt, 6));
    }

    internal static bool CanRetry(bool lost, bool cancelled, bool closing, int attempts) =>
        lost && !cancelled && !closing && attempts < Limit;

    private long? first;
    private long last;
    private volatile bool stable;

    internal static string Describe(Exception error, long connectedMs)
    {
        string kind = error is System.Net.Quic.QuicException quic
            ? $"QUIC {quic.QuicError}" : error.GetType().Name;
        return $"Cliente · interrupción {kind}, sesión activa {connectedMs} ms";
    }

    internal bool Stable => stable;

    // One decoder produces frames. Only the completed streak crosses threads.
    internal void Frame(long milliseconds)
    {
        if (stable) return;
        if (first is null || milliseconds - last > 2000 || milliseconds < last)
            first = milliseconds;
        last = milliseconds;
        stable = milliseconds - first.Value >= 5000;
    }
}
