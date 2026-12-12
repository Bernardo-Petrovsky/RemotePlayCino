namespace RemotePlay;

// Observe pending I/O, not time between packets: a sender waiting for capture data is
// different from a QUIC write that cannot advance. This never cancels or buffers video.
internal sealed class VideoTransferMonitor : IAsyncDisposable
{
    private static int nextId;
    private readonly string scope;
    private readonly long started = Environment.TickCount64;
    private readonly CancellationTokenSource monitoring;
    private readonly Task worker;
    private readonly PerformanceMetrics.Stall stall;
    private readonly Action? interruptCapture;
    private long pendingSince = -1;
    private long transferred;

    internal VideoTransferMonitor(string stage, string detail, CancellationToken stop, string role = "Anfitrión",
        PerformanceMetrics.Stall stall = PerformanceMetrics.Stall.None, Action? interruptCapture = null)
    {
        scope = $"{role} · {stage} {Interlocked.Increment(ref nextId)} ({detail})";
        this.stall = stall;
        this.interruptCapture = interruptCapture;
        monitoring = CancellationTokenSource.CreateLinkedTokenSource(stop);
        worker = ObserveAsync(monitoring.Token);
    }

    internal async ValueTask<int> ReadAsync(Stream source, Memory<byte> buffer, CancellationToken stop)
    {
        Volatile.Write(ref pendingSince, Environment.TickCount64);
        try
        {
            int read = await source.ReadAsync(buffer, stop).ConfigureAwait(false);
            Interlocked.Add(ref transferred, read);
            return read;
        }
        finally { Volatile.Write(ref pendingSince, -1); }
    }

    internal async ValueTask ReadExactlyAsync(Stream source, Memory<byte> buffer, CancellationToken stop)
    {
        while (!buffer.IsEmpty)
        {
            int read = await ReadAsync(source, buffer, stop).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException("Se terminó el video del codificador.");
            buffer = buffer[read..];
        }
    }

    internal async ValueTask WriteAsync(Stream target, ReadOnlyMemory<byte> buffer, CancellationToken stop)
    {
        Volatile.Write(ref pendingSince, Environment.TickCount64);
        try
        {
            await target.WriteAsync(buffer, stop).ConfigureAwait(false);
            Interlocked.Add(ref transferred, buffer.Length);
        }
        finally { Volatile.Write(ref pendingSince, -1); }
    }

    private async Task ObserveAsync(CancellationToken stop)
    {
        bool reported = false;
        long reportedBytes = 0, worst = 0, nextReport = 0;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(interruptCapture is null ? 500 : 125));
            while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false))
            {
                long now = Environment.TickCount64;
                long bytes = Interlocked.Read(ref transferred);
                if (reported && bytes != reportedBytes)
                {
                    ConnectionLog.Note($"{scope}: volvió a avanzar; parada observada de al menos {worst} ms; {bytes} bytes acumulados.");
                    reported = false;
                    worst = 0;
                    nextReport = 0;
                }
                long pending = Volatile.Read(ref pendingSince);
                if (interruptCapture is not null && pending >= 0 && now - pending >= 1000 &&
                    pending == Volatile.Read(ref pendingSince) && bytes == Interlocked.Read(ref transferred))
                {
                    ConnectionLog.Note($"{scope}: reiniciando captura tras {now - pending} ms sin datos ({bytes} bytes acumulados).");
                    interruptCapture();
                    return;
                }
                if (pending < 0 || now - pending < 1500)
                    continue;
                worst = Math.Max(worst, now - pending);
                if (now < nextReport)
                    continue;
                if (!reported) PerformanceMetrics.RecordStall(stall);
                reported = true;
                reportedBytes = bytes;
                nextReport = now + 3000;
                ConnectionLog.Note($"{scope}: sin avanzar desde hace {now - pending} ms; {bytes} bytes acumulados; {(now - started) / 1000} s de actividad.");
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { /* The session ended. */ }
    }

    public async ValueTask DisposeAsync()
    {
        await monitoring.CancelAsync().ConfigureAwait(false);
        try { await worker.ConfigureAwait(false); }
        finally { monitoring.Dispose(); }
    }
}
