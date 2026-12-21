using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RemotePlay;

// A local throughput/resource baseline, not a display-to-display latency measurement.
internal static class PerformanceBaseline
{
    private const int WarmupSeconds = 5;
    private const int MeasureSeconds = 30;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly ConcurrentDictionary<int, string> Processes = new();
    private static string capture = "unknown";
    internal sealed record Resources(double? CpuTotalPercent, double? EncoderCpuPercent, double? DecoderCpuPercent,
        double? GpuTotalPercent, double? GpuEncoderPercent, double? GpuDecoderPercent, double? GpuMemoryMiB);
    private sealed record Row(string Phase, double ElapsedSeconds, int? TargetFps, Resources Resources);

    internal static async Task RunAsync(string outputDirectory)
    {
        string output = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(output);
        if (File.Exists(Path.Combine(output, "baseline.json"))) throw new IOException("Use a new baseline directory.");
        var rows = new List<Row>();
        var phases = new List<object>();
        Processes[Environment.ProcessId] = "probe";
        ConnectionLog.Sink = line =>
        {
            Match started = Regex.Match(line, @"^(Anfitrión|Cliente) · FFmpeg iniciado; PID FFmpeg=(\d+);");
            if (started.Success)
                Processes[int.Parse(started.Groups[2].Value, CultureInfo.InvariantCulture)] = started.Groups[1].Value == "Anfitrión" ? "encoder" : "decoder";
            Match backend = Regex.Match(line, @"captura=([^;]+);");
            if (backend.Success) Volatile.Write(ref capture, backend.Groups[1].Value);
        };
        try
        {
            for (int i = 0; i < 5; i++)
            {
                long start = Stopwatch.GetTimestamp();
                var before = CpuTimes();
                await Task.Delay(1000);
                rows.Add(new("idle", i + 1, null, await ReadResourcesAsync(before, start)));
            }
            foreach (int fps in new[] { 60, 120 })
                phases.Add(await MeasureAsync(fps, rows));
            var report = new
            {
                Schema = 1, RecordedAtUtc = DateTimeOffset.UtcNow, AppVersion = "0.15.0", LoopbackOnly = true,
                HostAndClientOnSamePc = true, AudioEnabled = false, ControllerInputEnabled = false,
                LogicalProcessors = Environment.ProcessorCount, WarmupSeconds, MeasureSeconds,
                VideoEndToEndLatencyMeasured = false, DisplayPresentationMeasured = false,
                Limits = new[] { "Decoded frames are disposed without presenting a viewer.",
                    "Control RTT is not video latency; loopback is not a LAN/WAN measurement.",
                    "GPU utilization is device-wide; CPU totals include only this probe and its FFmpeg processes.",
                    "The captured desktop content is uncontrolled; frames are neither saved nor sent outside loopback." },
                IdleGpuPercent = Distribution(rows.Where(r => r.Phase == "idle").Select(r => r.Resources.GpuTotalPercent)),
                Phases = phases, Samples = rows
            };
            await File.WriteAllTextAsync(Path.Combine(output, "baseline.json"), JsonSerializer.Serialize(report, Json));
            using var csv = new StreamWriter(Path.Combine(output, "resources.csv"));
            csv.WriteLine("phase,elapsed_s,target_fps,cpu_group_pct,cpu_encoder_pct,cpu_decoder_pct,gpu_total_pct,gpu_encoder_pct,gpu_decoder_pct,gpu_memory_mib");
            foreach (Row row in rows)
                csv.WriteLine(string.Join(',', new[] { row.Phase, Number(row.ElapsedSeconds), row.TargetFps?.ToString(CultureInfo.InvariantCulture) ?? "",
                    Number(row.Resources.CpuTotalPercent), Number(row.Resources.EncoderCpuPercent), Number(row.Resources.DecoderCpuPercent),
                    Number(row.Resources.GpuTotalPercent), Number(row.Resources.GpuEncoderPercent), Number(row.Resources.GpuDecoderPercent), Number(row.Resources.GpuMemoryMiB) }));
            Console.WriteLine("BASELINE=" + Path.Combine(output, "baseline.json"));
        }
        finally { ConnectionLog.Sink = null; }
    }

    private static async Task<object> MeasureAsync(int fps, List<Row> rows)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(MeasureSeconds + WarmupSeconds + 35));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        using var certificate = RemoteSession.CreateCertificate();
        AccessCode code = AccessCode.Create(certificate);
        var port = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frameTimes = new ConcurrentQueue<long>();
        var rtts = new ConcurrentQueue<double>();
        string encoder = "", decoder = "";
        int measuring = 0, width = 0, height = 0;
        const string binding = "Esperando cliente en ";
        Task host = RemoteSession.HostAsync(IPAddress.Loopback, 0, certificate, code, status =>
        {
            if (status.StartsWith(binding, StringComparison.Ordinal)) port.TrySetResult(IPEndPoint.Parse(status[binding.Length..]).Port);
        }, _ => { }, stop.Token, codec => encoder = codec,
            new HostOptions(false, false, BandwidthMbps: 50, MaxFps: fps, Encoder: (int)VideoEncoder.Nvidia, RequireApproval: false));
        Task? client = null;
        try
        {
            int listening = await port.Task.WaitAsync(deadline.Token);
            client = RemoteSession.ConnectAsync(IPAddress.Loopback, listening, code, () => { }, frame =>
            {
                using (frame)
                {
                    width = frame.Width; height = frame.Height;
                    firstFrame.TrySetResult();
                    if (Volatile.Read(ref measuring) != 0) frameTimes.Enqueue(Stopwatch.GetTimestamp());
                }
            }, () => null, stop.Token, videoStatus: codec => decoder = codec,
                options: new ClientOptions(false, null, Qualities.Encode(1, fps == 60 ? 1 : 3), VideoDecoder.Nvidia,
                    NetworkStatus: (rtt, _, _) => { if (Volatile.Read(ref measuring) != 0 && double.IsFinite(rtt) && rtt >= 0) rtts.Enqueue(rtt); },
                    GuestName: "Medicion local", SendDesktopInput: false));
            Task ready = firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(20), deadline.Token);
            Task finished = await Task.WhenAny(ready, host, client);
            await finished;
            if (finished != ready) throw new IOException("The local video session ended during startup.");
            await Task.Delay(TimeSpan.FromSeconds(WarmupSeconds), deadline.Token);
            _ = PerformanceMetrics.Read(0, null, width, height);
            long started = Stopwatch.GetTimestamp();
            Volatile.Write(ref measuring, 1);
            for (int i = 0; i < MeasureSeconds; i++)
            {
                long tick = Stopwatch.GetTimestamp();
                var before = CpuTimes();
                await Task.Delay(1000, deadline.Token);
                rows.Add(new("1080p" + fps, Stopwatch.GetElapsedTime(started).TotalSeconds, fps, await ReadResourcesAsync(before, tick)));
                if (host.IsCompleted) { await host; throw new IOException("The host ended early."); }
                if (client.IsCompleted) { await client; throw new IOException("The client ended early."); }
            }
            Volatile.Write(ref measuring, 0);
            double elapsed = Stopwatch.GetElapsedTime(started).TotalSeconds;
            var metrics = PerformanceMetrics.Read((int)(elapsed * 1000), null, width, height);
            if (!encoder.Contains("NVIDIA NVENC", StringComparison.Ordinal)) throw new IOException("The host did not use NVENC: " + encoder);
            if (!decoder.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) throw new IOException("The client did not use NVIDIA decoding: " + decoder);
            long[] times = frameTimes.ToArray();
            if (times.Length < 10) throw new IOException("Too few frames for a baseline.");
            Row[] samples = rows.Where(r => r.TargetFps == fps).ToArray();
            var result = new
            {
                RequestedWidth = 1920, RequestedHeight = 1080, ActualWidth = width, ActualHeight = height, TargetFps = fps,
                Encoder = encoder, Decoder = decoder, CaptureBackend = Volatile.Read(ref capture),
                MeasuredSeconds = Math.Round(elapsed, 3), FramesDecoded = times.Length,
                DecodedFps = Math.Round(times.Length / elapsed, 3), HostFps = Math.Round(metrics.Encoded / elapsed, 3),
                DecodedFrameGapMs = Distribution(times.Zip(times.Skip(1), (a, b) => (double?)Stopwatch.GetElapsedTime(a, b).TotalMilliseconds)),
                ControlRttMs = Distribution(rtts.Select(x => (double?)x)),
                CpuGroupPercent = Distribution(samples.Select(x => x.Resources.CpuTotalPercent)),
                EncoderCpuPercent = Distribution(samples.Select(x => x.Resources.EncoderCpuPercent)),
                DecoderCpuPercent = Distribution(samples.Select(x => x.Resources.DecoderCpuPercent)),
                GpuTotalPercent = Distribution(samples.Select(x => x.Resources.GpuTotalPercent)),
                GpuEncoderPercent = Distribution(samples.Select(x => x.Resources.GpuEncoderPercent)),
                GpuDecoderPercent = Distribution(samples.Select(x => x.Resources.GpuDecoderPercent)),
                metrics.HostQueueDrops, metrics.CaptureGaps, metrics.SendStalls, metrics.ReceiveStalls, metrics.DecoderInputStalls, metrics.VideoRestarts,
                VideoEndToEndLatencyMs = (double?)null, RenderedFrames = 0
            };
            Console.WriteLine(JsonSerializer.Serialize(result));
            return result;
        }
        finally
        {
            Volatile.Write(ref measuring, 0);
            await stop.CancelAsync();
            await Task.WhenAll(new[] { host, client ?? Task.CompletedTask }).WaitAsync(TimeSpan.FromSeconds(15))
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    internal static void ObserveProcess(int id, string role) => Processes[id] = role;

    internal static Dictionary<int, (double Cpu, string Role)> CpuTimes()
    {
        var result = new Dictionary<int, (double, string)>();
        foreach (var (id, role) in Processes)
        {
            try { using var process = Process.GetProcessById(id); result[id] = (process.TotalProcessorTime.TotalMilliseconds, role); }
            catch (ArgumentException) { Processes.TryRemove(id, out _); }
            catch (InvalidOperationException) { Processes.TryRemove(id, out _); }
        }
        return result;
    }

    internal static async Task<Resources> ReadResourcesAsync(Dictionary<int, (double Cpu, string Role)> before, long started)
    {
        double elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var after = CpuTimes();
        var cpu = after.Where(p => before.ContainsKey(p.Key)).Select(p =>
            (p.Value.Role, Percent: Math.Max(0, p.Value.Cpu - before[p.Key].Cpu) / elapsedMs / Environment.ProcessorCount * 100)).ToArray();
        double? ReadCpu(string role) => cpu.Any(x => x.Role == role) ? cpu.Where(x => x.Role == role).Sum(x => x.Percent) : null;
        double? gpu = null, encode = null, decode = null, memory = null;
        string utility = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");
        if (File.Exists(utility))
        {
            using var process = new Process { StartInfo = new ProcessStartInfo(utility)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } };
            process.StartInfo.ArgumentList.Add("--query-gpu=utilization.gpu,utilization.encoder,utilization.decoder,memory.used");
            process.StartInfo.ArgumentList.Add("--format=csv,noheader,nounits");
            process.StartInfo.ArgumentList.Add("--id=0");
            process.Start();
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                string[] values = (await stdout).Trim().Split(',');
                _ = await stderr;
                if (process.ExitCode == 0 && values.Length == 4)
                {
                    gpu = Parse(values[0]); encode = Parse(values[1]); decode = Parse(values[2]); memory = Parse(values[3]);
                }
            }
            catch (OperationCanceledException) { if (!process.HasExited) process.Kill(); }
        }
        return new(cpu.Length == 0 ? null : cpu.Sum(x => x.Percent), ReadCpu("encoder"), ReadCpu("decoder"), gpu, encode, decode, memory);
    }

    private static double? Parse(string value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : null;
    private static string Number(double? value) => value?.ToString("F3", CultureInfo.InvariantCulture) ?? "";
    private static object Distribution(IEnumerable<double?> values)
    {
        double[] sorted = values.Where(x => x.HasValue && double.IsFinite(x.Value)).Select(x => x!.Value).Order().ToArray();
        double? Percentile(double p) => sorted.Length == 0 ? null : Math.Round(sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1)], 3);
        return new { Count = sorted.Length, Mean = sorted.Length == 0 ? (double?)null : Math.Round(sorted.Average(), 3), P50 = Percentile(.50), P95 = Percentile(.95), Max = Percentile(1) };
    }
}
