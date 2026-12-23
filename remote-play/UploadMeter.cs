namespace RemotePlay;

/// <summary>
/// Tells whether one guest's connection keeps up with the video. The sender counts bytes QUIC accepted and
/// frames skipped because the queue filled up; the window reads both about once a second.
/// </summary>
internal sealed class UploadMeter
{
    // One skipped burst is a passing hiccup. Three bad seconds in ten mean the link can't carry this quality.
    private const int History = 10, WeakSeconds = 3;
    private readonly Queue<double?> recent = new(History); // Mbps delivered in a weak second; null when it kept up.
    private long sentBytes, skippedFrames;

    internal void Sent(int bytes) => Interlocked.Add(ref sentBytes, bytes);
    internal void Skipped() => Interlocked.Increment(ref skippedFrames);

    /// <summary>Mbps that really get through when they aren't enough; null while the connection keeps up.</summary>
    internal double? ShortfallMbps { get; private set; }

    /// <summary>Called only from the window's timer.</summary>
    internal void Sample(TimeSpan interval)
    {
        long bytes = Interlocked.Exchange(ref sentBytes, 0), skipped = Interlocked.Exchange(ref skippedFrames, 0);
        if (interval <= TimeSpan.Zero) return;
        if (recent.Count == History) recent.Dequeue();
        recent.Enqueue(skipped > 0 ? bytes * 8 / interval.TotalSeconds / 1_000_000 : null);
        double[] weak = [.. recent.OfType<double>()];
        // Once shown, the warning stays until ten good seconds in a row, so it doesn't blink.
        if (weak.Length >= WeakSeconds || (weak.Length > 0 && ShortfallMbps is not null))
            ShortfallMbps = weak.Average();
        else
            ShortfallMbps = null;
    }

    /// <summary>Another quality needs a fresh judgement.</summary>
    internal void Reset()
    {
        recent.Clear();
        ShortfallMbps = null;
    }

    /// <summary>What the host reads on the guest's card, with the highest limit that leaves a 20 % margin.</summary>
    internal static string Describe(double deliveredMbps, int wantedMbps, IEnumerable<int> limits)
    {
        int limit = limits.Where(option => option > 0 && option <= deliveredMbps * 0.8).DefaultIfEmpty(0).Max();
        string advice = limit > 0 ? $"Prueba «Video por invitado» en {limit} Mbps." : "Pide al invitado una resolución menor.";
        return $"⚠ La conexión no alcanza: pasan {deliveredMbps:0} de {wantedMbps} Mbps. {advice}";
    }
}
