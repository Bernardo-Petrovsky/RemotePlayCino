namespace RemotePlay;

internal sealed class LocalVideoLimit
{
    private const int LimitAt = 4; // Keep the resource safeguard independent from the eight-guest input limit.
    private readonly Lock gate = new();
    private int guests;
    private TaskCompletionSource changed = NewSignal();

    internal (bool Limited, Task Changed) Snapshot()
    {
        lock (gate)
            return (guests >= LimitAt, changed.Task);
    }

    internal void Join() => Update(1);
    internal void Leave() => Update(-1);

    private void Update(int step)
    {
        lock (gate)
        {
            bool previous = guests >= LimitAt;
            guests += step;
            if (previous != (guests >= LimitAt))
            {
                changed.TrySetResult();
                changed = NewSignal();
            }
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
