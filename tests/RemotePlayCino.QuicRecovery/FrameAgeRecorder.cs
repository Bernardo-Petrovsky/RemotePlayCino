using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace RemotePlay;

internal sealed class FrameAgeRecorder(Func<long>? readClock = null)
{
    internal sealed record SourceStamp(long Started, long Completed);
    internal sealed record Sample(uint SourceId, double SourcePaintMs, double SourceToDecodedMs,
        double SourceToDrawnMs, double PaintCompleteToDrawnMs, double DecodedToDrawnMs, double MarkerReadMs);
    private sealed class Observation(uint id, SourceStamp source, long decoded, double readMs)
    {
        internal readonly uint Id = id;
        internal readonly SourceStamp Source = source;
        internal readonly long Decoded = decoded;
        internal readonly double ReadMs = readMs;
        internal int Drawn;
    }

    private const int HistoryLimit = 8192;
    private readonly ConcurrentDictionary<uint, SourceStamp> sources = new();
    private readonly ConcurrentQueue<uint> history = new();
    private readonly ConditionalWeakTable<VideoFrame, Observation> observations = new();
    private readonly ConcurrentQueue<Sample> samples = new();
    private long measuring;
    private long sourcePaints;
    private long decoded, invalidMarker, unknownSource, invalidClock;
    private long inspected;
    private long drawn, matchedDecoded;
    private readonly Func<long> now = readClock ?? Stopwatch.GetTimestamp;
    private readonly ConcurrentDictionary<FrameAgeMarker.Failure, int> failures = new();
    private readonly ConcurrentDictionary<FrameAgeMarker.Failure, int> allFailures = new();
    private int[]? referenceLevels;
    private Size frameSize;
    internal TaskCompletionSource FirstMatchedFrame { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Sample[] Samples => samples.ToArray();
    internal bool HasReliableCoverage => Interlocked.Read(ref decoded) >= 30 && samples.Count >= 30 &&
        Interlocked.Read(ref matchedDecoded) >= Interlocked.Read(ref decoded) * .99 &&
        samples.Count >= Interlocked.Read(ref drawn) * .99 &&
        Interlocked.Read(ref unknownSource) == 0 && Interlocked.Read(ref invalidClock) == 0;

    internal void Publish(uint id, long started, long completed)
    {
        if (completed < started) throw new ArgumentException("The source clock moved backwards.");
        if (!sources.TryAdd(id, new(started, completed))) throw new ArgumentException("A source frame ID was reused.");
        history.Enqueue(id);
        while (history.Count > HistoryLimit && history.TryDequeue(out uint old)) sources.TryRemove(old, out _);
        if (Volatile.Read(ref measuring) != 0) Interlocked.Increment(ref sourcePaints);
    }

    internal void Start() => Volatile.Write(ref measuring, Stopwatch.GetTimestamp());
    internal void Stop() => Volatile.Write(ref measuring, 0);

    internal void Decoded(VideoFrame frame, long at)
    {
        Interlocked.Increment(ref inspected);
        frameSize = frame.Size;
        bool active = Volatile.Read(ref measuring) != 0;
        if (active) Interlocked.Increment(ref decoded);
        if (!FrameAgeMarker.TryRead(frame, out uint id, out var failure))
        {
            allFailures.AddOrUpdate(failure, 1, (_, count) => count + 1);
            referenceLevels = FrameAgeMarker.ReferenceLevels(frame);
            if (active)
            {
                failures.AddOrUpdate(failure, 1, (_, count) => count + 1);
                Interlocked.Increment(ref invalidMarker);
            }
            return;
        }
        if (!sources.TryGetValue(id, out SourceStamp? source))
        {
            if (active) Interlocked.Increment(ref unknownSource);
            return;
        }
        if (at < source.Completed)
        {
            if (active) Interlocked.Increment(ref invalidClock);
            return;
        }
        FirstMatchedFrame.TrySetResult();
        if (active)
        {
            double readMs = Ms(at, now());
            if (readMs < 0) { Interlocked.Increment(ref invalidClock); return; }
            observations.Add(frame, new(id, source, at, readMs));
            Interlocked.Increment(ref matchedDecoded);
        }
    }

    internal void Drawn(VideoFrame frame, long at)
    {
        if (Volatile.Read(ref measuring) == 0) return;
        bool matched = observations.TryGetValue(frame, out Observation? observation);
        if (matched && Interlocked.Exchange(ref observation!.Drawn, 1) != 0) return;
        Interlocked.Increment(ref drawn);
        if (!matched || observation is null) return;
        if (at < observation.Decoded) { Interlocked.Increment(ref invalidClock); return; }
        SourceStamp source = observation.Source;
        samples.Enqueue(new(observation.Id, Ms(source.Started, source.Completed), Ms(source.Started, observation.Decoded),
            Ms(source.Started, at), Ms(source.Completed, at), Ms(observation.Decoded, at), observation.ReadMs));
    }

    internal object Summary(double elapsedSeconds)
    {
        Sample[] rows = Samples;
        Sample[] unique = rows.GroupBy(r => r.SourceId).Select(g => g.First()).ToArray();
        return new
        {
            SourcePaints = Interlocked.Read(ref sourcePaints), DecodedFrames = Interlocked.Read(ref decoded),
            ObservedIncludingWarmup = Interlocked.Read(ref inspected),
            SourceHistoryCount = sources.Count, FrameSize = new { frameSize.Width, frameSize.Height },
            LastRejectedReferenceLevels = referenceLevels,
            DrawnFrames = Interlocked.Read(ref drawn), MatchedDecodedFrames = Interlocked.Read(ref matchedDecoded),
            MatchedDraws = rows.Length, UniqueSourceFramesDrawn = unique.Length,
            RepeatedContentDraws = rows.Length - unique.Length,
            SourcePaintsPerSecond = Math.Round(Interlocked.Read(ref sourcePaints) / elapsedSeconds, 3),
            UniqueSourceFpsDrawn = Math.Round(unique.Length / elapsedSeconds, 3),
            DrawnFps = Math.Round(Interlocked.Read(ref drawn) / elapsedSeconds, 3),
            MatchedDrawnFps = Math.Round(rows.Length / elapsedSeconds, 3),
            MarkerCoverage = Interlocked.Read(ref decoded) == 0 ? (double?)null :
                Math.Round(Interlocked.Read(ref matchedDecoded) / (double)Interlocked.Read(ref decoded), 5),
            InvalidMarkers = Interlocked.Read(ref invalidMarker), UnknownSourceIds = Interlocked.Read(ref unknownSource),
            InvalidClockSamples = Interlocked.Read(ref invalidClock),
            ReliableCoverage = HasReliableCoverage,
            MarkerFailures = failures.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value),
            MarkerFailuresIncludingWarmup = allFailures.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value),
            SourcePaintMs = Stats(rows.Select(r => r.SourcePaintMs)),
            SourcePaintStartToDecodedMs = Stats(rows.Select(r => r.SourceToDecodedMs)),
            SourcePaintStartToDrawnMs = Stats(rows.Select(r => r.SourceToDrawnMs)),
            SourcePaintCompleteToDrawnMs = Stats(rows.Select(r => r.PaintCompleteToDrawnMs)),
            FirstDrawOfEachSourceFrameMs = Stats(unique.Select(r => r.SourceToDrawnMs)),
            DecodedToDrawnMs = Stats(rows.Select(r => r.DecodedToDrawnMs)),
            MarkerReadMs = Stats(rows.Select(r => r.MarkerReadMs))
        };
    }

    internal static object Stats(IEnumerable<double> values)
    {
        double[] sorted = values.Where(double.IsFinite).Order().ToArray();
        double? Percentile(double p) => sorted.Length == 0 ? null : Math.Round(sorted[(int)Math.Ceiling(p * sorted.Length) - 1], 3);
        return new { Count = sorted.Length, Mean = sorted.Length == 0 ? (double?)null : Math.Round(sorted.Average(), 3),
            P50 = Percentile(.5), P95 = Percentile(.95), Max = Percentile(1) };
    }

    private static double Ms(long start, long end) => Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
}
