namespace RemotePlay;

internal static class VideoStreamLifetime
{
    internal static async Task ReceiveAsync(Task readsClosed, Func<CancellationToken, Task> receive, CancellationToken stop)
    {
        using var segment = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task receiving = receive(segment.Token);
        try
        {
            // A decoder can stop consuming input while the QUIC stream is reset. Observe
            // that reset independently of the next network ReadAsync.
            if (await Task.WhenAny(receiving, readsClosed).ConfigureAwait(false) == readsClosed && readsClosed.IsFaulted)
                await readsClosed.ConfigureAwait(false);
            await receiving.ConfigureAwait(false);
        }
        finally
        {
            await segment.CancelAsync().ConfigureAwait(false);
            await receiving.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}

internal sealed class VideoSendStalledException(TimeSpan limit, Exception inner)
    : TimeoutException($"El envío de video no pudo avanzar durante {limit.TotalSeconds:0.#} segundos.", inner);

internal sealed class VideoCaptureInterruptedException(Exception? inner)
    : IOException("La captura de video compartida se detuvo.", inner);

internal sealed class VideoRecoveryBudget
{
    internal int Attempts { get; private set; }
    private bool replacedBlockedStream;

    internal bool TryRecover(TimeSpan active, bool sendStalled = false)
    {
        if (active >= TimeSpan.FromMinutes(1))
        {
            Attempts = 0;
            replacedBlockedStream = false;
        }
        if (Attempts >= 3 || (sendStalled && replacedBlockedStream)) return false;
        Attempts++;
        replacedBlockedStream |= sendStalled;
        return true;
    }
}
