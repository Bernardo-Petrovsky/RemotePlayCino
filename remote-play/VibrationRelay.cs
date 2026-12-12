namespace RemotePlay;

// Keeps the latest vibration the console asked for and sends it to the guest when it changes,
// then repeats it while a motor is on so the guest can tell the connection is alive.
internal sealed class VibrationRelay(TimeSpan? heartbeat = null)
{
    private readonly TimeSpan period = heartbeat ?? TimeSpan.FromMilliseconds(500);
    private readonly Lock gate = new();
    private readonly SemaphoreSlim signal = new(0);
    private byte left, right;
    private bool dirty;

    internal (byte Left, byte Right) Current
    {
        get { lock (gate) return (left, right); }
    }

    internal void Set(byte newLeft, byte newRight)
    {
        lock (gate)
        {
            if (newLeft == left && newRight == right)
                return;
            left = newLeft;
            right = newRight;
            dirty = true;
        }
        signal.Release();
    }

    internal async Task RunAsync(Func<byte, byte, CancellationToken, Task> send, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await signal.WaitAsync(period, stop); }
            catch (OperationCanceledException) { return; }
            while (signal.CurrentCount > 0)
                signal.Wait(0);
            byte currentLeft, currentRight;
            bool due;
            lock (gate)
            {
                currentLeft = left;
                currentRight = right;
                due = dirty || (currentLeft | currentRight) != 0;
                dirty = false;
            }
            if (due)
                await send(currentLeft, currentRight, stop);
        }
    }
}
