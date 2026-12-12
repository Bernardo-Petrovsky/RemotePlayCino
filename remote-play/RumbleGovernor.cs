namespace RemotePlay;

// Applies the vibration the host asks for and turns it off if the host stops refreshing it (lost connection).
internal sealed class RumbleGovernor(Action<byte, byte> apply, TimeSpan timeout, Func<long> clockMs)
{
    private const long ReapplyMs = 350;
    internal const uint MotorLeaseMs = 1250;
    private readonly Lock gate = new();
    private byte left, right;
    private long lastUpdate, lastApply;

    internal void Update(byte newLeft, byte newRight)
    {
        lock (gate)
        {
            long now = clockMs();
            bool active = (left | right) != 0;
            lastUpdate = now;
            if ((newLeft | newRight) == 0 && !active)
                return;
            if (newLeft == left && newRight == right && now - lastApply < ReapplyMs)
                return;
            left = newLeft;
            right = newRight;
            lastApply = now;
            apply(newLeft, newRight);
        }
    }

    internal void Tick()
    {
        lock (gate)
        {
            if ((left | right) == 0 || clockMs() - lastUpdate <= (long)timeout.TotalMilliseconds)
                return;
            left = 0;
            right = 0;
            apply(0, 0);
        }
    }
}
