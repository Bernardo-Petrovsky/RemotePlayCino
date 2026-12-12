using System.Diagnostics;
using System.Globalization;

namespace RemotePlay;

internal static class EncoderTiming
{
    private static readonly Dictionary<string, List<(long Time, double Pts)>> Samples = new();
    private static readonly Lock Gate = new();

    internal static async Task<string> ReadAsync(StreamReader reader)
    {
        var errors = new Queue<string>();
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.Contains("showinfo", StringComparison.Ordinal) && line.Contains(" n:", StringComparison.Ordinal))
                Record("source", line, "pts_time:");
            else if (line.Contains("filter ->", StringComparison.Ordinal))
                Record("filter", line, "pts_time:");
            else if (line.Contains("encoder <-", StringComparison.Ordinal))
                Record("encoder-in", line, "frame_pts_time:");
            else if (line.Contains("encoder ->", StringComparison.Ordinal))
                Record("encoder-out", line, "pkt_pts_time:");
            else if (line.Contains("muxer <-", StringComparison.Ordinal))
                Record("muxer", line, "pts_time:");
            else if (!line.Contains("showinfo", StringComparison.Ordinal))
            {
                if (errors.Count == 12) errors.Dequeue();
                errors.Enqueue(line);
            }
        }
        return string.Join(Environment.NewLine, errors);
    }

    internal static void Record(string stage, string line, string field)
    {
        int index = line.IndexOf(field, StringComparison.Ordinal);
        if (index < 0) return;
        ReadOnlySpan<char> value = line.AsSpan(index + field.Length).TrimStart();
        int end = value.IndexOf(' ');
        if (end >= 0) value = value[..end];
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double pts))
            Record(stage, pts);
    }

    internal static void Record(string stage, double pts)
    {
        long now = Stopwatch.GetTimestamp();
        lock (Gate)
        {
            if (!Samples.TryGetValue(stage, out var rows)) Samples.Add(stage, rows = []);
            rows.Add((now, pts));
        }
    }

    internal static void Write(string path)
    {
        using var output = new StreamWriter(path);
        output.WriteLine("stage,wall_ms,pts_s");
        lock (Gate)
        {
            long start = Samples.Values.SelectMany(rows => rows).Min(row => row.Time);
            foreach (var (stage, rows) in Samples)
                foreach (var row in rows)
                    output.WriteLine(FormattableString.Invariant($"{stage},{Stopwatch.GetElapsedTime(start, row.Time).TotalMilliseconds:F3},{row.Pts:F6}"));
        }
    }
}
