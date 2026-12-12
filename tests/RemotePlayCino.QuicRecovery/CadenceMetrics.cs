using System.Collections.Concurrent;
using System.Diagnostics;

namespace RemotePlay;

internal static class CadenceMetrics
{
    internal static string? CaptureFilter;
    private static readonly Lock Gate = new();
    private static readonly List<(long Tick, uint Pts)> Capture = [], Sent = [], ReceivedFrames = [], DecodedFrames = [];
    private static readonly ConcurrentQueue<uint> Pending = new();
    private static readonly List<double> DecoderWrites = [];
    private static readonly FlvParser Parser = new();

    internal static void Captured(ReadOnlySpan<byte> tag) => Packet(tag, Capture, false);
    internal static void Sending(ReadOnlySpan<byte> packet) => Packet(packet, Sent, false);
    internal static void Receiving(ReadOnlySpan<byte> chunk) => Parser.Feed(chunk);
    internal static void DecoderWrite(long started)
    {
        lock (Gate) DecoderWrites.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }
    internal static void Decoded()
    {
        if (Pending.TryDequeue(out uint pts))
            lock (Gate) DecodedFrames.Add((Stopwatch.GetTimestamp(), pts));
    }

    private static void Packet(ReadOnlySpan<byte> packet, List<(long Tick, uint Pts)> list, bool received)
    {
        int offset = packet.Length >= 13 && packet[..3].SequenceEqual("FLV"u8) ? 13 : 0;
        while (offset + 16 <= packet.Length)
        {
            int body = packet[offset + 1] << 16 | packet[offset + 2] << 8 | packet[offset + 3];
            int length = 11 + body + 4;
            if (length > packet.Length - offset) break;
            if (packet[offset] == 9 && body >= 5 && (packet[offset + 11] & 15) == 7 && packet[offset + 12] == 1)
            {
                uint pts = (uint)(packet[offset + 7] << 24 | packet[offset + 4] << 16 | packet[offset + 5] << 8 | packet[offset + 6]);
                Add(list, pts, received);
            }
            offset += length;
        }
    }
    private static void Add(List<(long Tick, uint Pts)> list, uint pts, bool received)
    {
        if (ReferenceEquals(list, Capture)) EncoderTiming.Record("app-flv", pts / 1000.0);
        lock (Gate) list.Add((Stopwatch.GetTimestamp(), pts));
        if (received) Pending.Enqueue(pts);
    }

    internal static object Summary()
    {
        lock (Gate)
        {
            return new
            {
                Capture = Stage(Capture), Sent = Stage(Sent), Received = Stage(ReceivedFrames), Decoded = Stage(DecodedFrames),
                CaptureToSendMs = Latency(Capture, Sent), SendToReceiveMs = Latency(Sent, ReceivedFrames),
                SendToDecodedMs = Latency(Sent, DecodedFrames), CaptureToDecodedMs = Latency(Capture, DecodedFrames),
                DecoderWriteMs = Distribution(DecoderWrites.ToArray()),
                PendingFrameTags = Pending.Count
            };
        }
    }
    private static object Stage(List<(long Tick, uint Pts)> samples)
    {
        if (samples.Count < 2) return new { Frames = samples.Count };
        long warmup = samples[0].Tick + 5 * Stopwatch.Frequency;
        var stable = samples.Where(s => s.Tick >= warmup).ToArray();
        if (stable.Length < 2) return new { Frames = samples.Count };
        double[] gaps = stable.Zip(stable.Skip(1), (a, b) => Stopwatch.GetElapsedTime(a.Tick, b.Tick).TotalMilliseconds).ToArray();
        int completeSeconds = (int)((stable[^1].Tick - warmup) / Stopwatch.Frequency);
        var buckets = new int[completeSeconds];
        foreach (var sample in stable)
        {
            long second = (sample.Tick - warmup) / Stopwatch.Frequency;
            if (second < buckets.Length) buckets[second]++;
        }
        return new
        {
            Frames = samples.Count, StableFrames = stable.Length,
            MeanFps = Math.Round((stable.Length - 1) / Stopwatch.GetElapsedTime(stable[0].Tick, stable[^1].Tick).TotalSeconds, 3),
            OneSecondMin = buckets.Skip(1).DefaultIfEmpty(0).Min(),
            OneSecondMax = buckets.Skip(1).DefaultIfEmpty(0).Max(),
            GapMs = Distribution(gaps), PtsDeltaMs = stable[^1].Pts - stable[0].Pts,
            WallDeltaMs = Math.Round(Stopwatch.GetElapsedTime(stable[0].Tick, stable[^1].Tick).TotalMilliseconds, 2)
        };
    }
    private static object Latency(List<(long Tick, uint Pts)> start, List<(long Tick, uint Pts)> end)
    {
        var first = start.GroupBy(s => s.Pts).ToDictionary(g => g.Key, g => g.First().Tick);
        long warmup = start.Count == 0 ? 0 : start[0].Tick + 5 * Stopwatch.Frequency;
        return Distribution(end.Where(s => first.TryGetValue(s.Pts, out long t) && t >= warmup)
            .Select(s => Stopwatch.GetElapsedTime(first[s.Pts], s.Tick).TotalMilliseconds).ToArray());
    }
    private static object Distribution(double[] values)
    {
        Array.Sort(values);
        if (values.Length == 0) return new { Count = 0 };
        double P(double p) => Math.Round(values[Math.Min(values.Length - 1, (int)(values.Length * p))], 3);
        return new { Count = values.Length, Mean = Math.Round(values.Average(), 3), P50 = P(.5), P95 = P(.95), P99 = P(.99), Max = P(1) };
    }

    private sealed class FlvParser
    {
        private readonly byte[] header = new byte[13];
        private int prefix = 13, filled, body, remaining, firstByte, secondByte;
        private bool readingBody;
        private uint pts;
        internal void Feed(ReadOnlySpan<byte> chunk)
        {
            foreach (byte value in chunk)
            {
                if (prefix > 0) { prefix--; continue; }
                if (!readingBody)
                {
                    header[filled++] = value;
                    if (filled != 11) continue;
                    body = header[1] << 16 | header[2] << 8 | header[3];
                    pts = (uint)(header[7] << 24 | header[4] << 16 | header[5] << 8 | header[6]);
                    remaining = body + 4; firstByte = secondByte = -1;
                    filled = 0; readingBody = true;
                }
                else
                {
                    int offset = body + 4 - remaining;
                    if (offset == 0) firstByte = value;
                    if (offset == 1) secondByte = value;
                    if (--remaining != 0) continue;
                    if (header[0] == 9 && body >= 5 && (firstByte & 15) == 7 && secondByte == 1)
                        Add(ReceivedFrames, pts, true);
                    readingBody = false;
                }
            }
        }
    }
}
