using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RemotePlay;

// Only typed measurements reach the export. Never pass connection strings or log text here.
internal static class PerformanceMetrics
{
    private static long encoded, decoded, displayed, viewerDrops, sendDrops;
    private static long captureGaps, sendStalls, networkStalls, decoderStalls, videoRestarts;
    private static long capturePeakTicks, decodePeakTicks, lastDecoded;

    internal static void RecordEncoded(TimeSpan gap)
    {
        Interlocked.Increment(ref encoded);
        Peak(ref capturePeakTicks, gap.Ticks);
    }

    internal static void RecordDecoded()
    {
        long now = Stopwatch.GetTimestamp();
        long previous = Interlocked.Exchange(ref lastDecoded, now);
        Interlocked.Increment(ref decoded);
        if (previous != 0)
            Peak(ref decodePeakTicks, Stopwatch.GetElapsedTime(previous, now).Ticks);
    }

    internal static void StartDecoder() => Interlocked.Exchange(ref lastDecoded, 0);
    internal static void RecordDisplayed() => Interlocked.Increment(ref displayed);
    internal static void ViewerDrop() => Interlocked.Increment(ref viewerDrops);
    internal static void SendDrop() => Interlocked.Increment(ref sendDrops);
    internal static void CaptureGap() => Interlocked.Increment(ref captureGaps);
    internal static void VideoRestart() => Interlocked.Increment(ref videoRestarts);

    internal enum Stall { None, Send, Receive, DecoderInput }

    internal static void RecordStall(Stall stall)
    {
        switch (stall)
        {
            case Stall.Send: Interlocked.Increment(ref sendStalls); break;
            case Stall.Receive: Interlocked.Increment(ref networkStalls); break;
            case Stall.DecoderInput: Interlocked.Increment(ref decoderStalls); break;
        }
    }

    private static void Peak(ref long location, long value)
    {
        long before;
        do
        {
            before = Interlocked.Read(ref location);
            if (before >= value) return;
        } while (Interlocked.CompareExchange(ref location, value, before) != before);
    }

    internal static Sample Read(int elapsedMs, double? rttMs, int? width, int? height) =>
        new(elapsedMs, Interlocked.Exchange(ref encoded, 0), Interlocked.Exchange(ref decoded, 0),
            Interlocked.Exchange(ref displayed, 0), Interlocked.Exchange(ref viewerDrops, 0),
            Interlocked.Exchange(ref sendDrops, 0), Interlocked.Exchange(ref captureGaps, 0),
            Interlocked.Exchange(ref sendStalls, 0), Interlocked.Exchange(ref networkStalls, 0),
            Interlocked.Exchange(ref decoderStalls, 0), Interlocked.Exchange(ref videoRestarts, 0),
            Math.Round(TimeSpan.FromTicks(Interlocked.Exchange(ref capturePeakTicks, 0)).TotalMilliseconds, 1),
            Math.Round(TimeSpan.FromTicks(Interlocked.Exchange(ref decodePeakTicks, 0)).TotalMilliseconds, 1),
            rttMs is double rtt && double.IsFinite(rtt) && rtt >= 0 ? Math.Round(rtt, 1) : null, width, height);

    internal sealed record Sample(int WindowMs, long Encoded, long Decoded, long Displayed, long ViewerDrops,
        long HostQueueDrops, long CaptureGaps, long SendStalls, long ReceiveStalls, long DecoderInputStalls,
        long VideoRestarts, double PeakEncoderOutputGapMs, double PeakDecoderOutputGapMs, double? RttMs,
        int? Width, int? Height);
}

internal sealed class DiagnosticHistory
{
    internal const int Capacity = 300;
    private readonly Queue<PerformanceMetrics.Sample> samples = new(Capacity);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal void Add(PerformanceMetrics.Sample sample)
    {
        if (samples.Count == Capacity) samples.Dequeue();
        samples.Enqueue(sample);
    }

    internal string Export(Version version, object? connection = null) => JsonSerializer.Serialize(new ExportData(
        connection is null ? 1 : 2, version.ToString(), samples.ToArray(), connection), JsonOptions);

    private sealed record ExportData(int Schema, string AppVersion, PerformanceMetrics.Sample[] Samples,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Connection);
}
