using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace RemotePlay;

internal static class AudioOptimizationProbe
{
    internal static async Task RunAsync(string outputDirectory)
    {
        string output = Path.GetFullPath(outputDirectory);
        if (File.Exists(Path.Combine(output, "audio-optimization.json"))) throw new IOException("Use a new output directory.");
        Directory.CreateDirectory(output);
        object pcm = BenchmarkPcm();
        object direct = await CaptureAsync(shared: false);
        object shared = await CaptureAsync(shared: true);
        var report = new { Schema = 1, RecordedAtUtc = DateTimeOffset.UtcNow, Guests = 8,
            LogicalProcessors = Environment.ProcessorCount, PcmConversion = pcm, Direct = direct, Shared = shared,
            Limits = new[] { "Captures the default Windows loopback output into byte counters; no recording, replay or external transmission.",
                "Both capture phases use the optimized PCM conversion; the isolated scalar/copy benchmark measures that change separately.",
                "Short sequential measurements; background load and source sound are uncontrolled.",
                "No QUIC audio throughput, GPU improvement, game performance or Internet capacity is measured." } };
        await File.WriteAllTextAsync(Path.Combine(output, "audio-optimization.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("AUDIO_OPTIMIZATION=" + Path.Combine(output, "audio-optimization.json"));
    }

    private static object BenchmarkPcm()
    {
        byte[] input = new byte[1920]; new Random(42).NextBytes(input);
        if (!Scalar(input).AsSpan().SequenceEqual(Pcm16Conversion.Convert(input, 2, 4, false)))
            throw new IOException("PCM byte equivalence failed.");
        for (int i = 0; i < 2000; i++) { GC.KeepAlive(Scalar(input)); GC.KeepAlive(Pcm16Conversion.Convert(input, 2, 4, false)); }
        var before = new List<double>(); var after = new List<double>();
        for (int batch = 0; batch < 9; batch++)
        {
            if (batch % 2 == 0) { before.Add(Measure(false)); after.Add(Measure(true)); }
            else { after.Add(Measure(true)); before.Add(Measure(false)); }
        }
        double Measure(bool optimized)
        {
            long started = Stopwatch.GetTimestamp();
            for (int i = 0; i < 5000; i++) GC.KeepAlive(optimized ? Pcm16Conversion.Convert(input, 2, 4, false) : Scalar(input));
            return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        return new { ChunkBytes = input.Length, ChunksPerBatch = 5000, Batches = 9, BytesIdentical = true,
            BeforeScalarMs = FrameAgeRecorder.Stats(before), AfterCopyMs = FrameAgeRecorder.Stats(after),
            MedianSpeedup = Math.Round(before.Order().ElementAt(4) / after.Order().ElementAt(4), 3) };
    }

    // The PCM16 conversion loop from Features.cs before the optimization.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static byte[] Scalar(byte[] input)
    {
        byte[] pcm = new byte[input.Length]; int offset = 0;
        for (int frame = 0; frame < input.Length / 4; frame++)
            for (int channel = 0; channel < 2; channel++)
            { short sample = BitConverter.ToInt16(input, frame * 4 + channel * 2); BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(offset), sample); offset += 2; }
        return pcm;
    }

    private static async Task<object> CaptureAsync(bool shared)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        int starts = 0, ended = 0;
        async Task Capture(Stream target, SharedAudioHub.Source source, Action<string> status, CancellationToken token)
        {
            Interlocked.Increment(ref starts);
            try { await AudioFeed.SendAsync(target, true, status, token, standardFormat: true); }
            finally { Interlocked.Increment(ref ended); }
        }
        var hub = new SharedAudioHub(Capture);
        var sinks = Enumerable.Range(0, 8).Select(_ => new ByteCounter()).ToArray();
        Task[] sends = sinks.Select(sink => Task.Run(() => shared
            ? hub.SendAsync(sink, true, _ => { }, stop.Token, standardFormat: true)
            : Capture(sink, new(null, 0, null, true), _ => { }, stop.Token))).ToArray();
        object result;
        try
        {
            Task ready = Task.WhenAll(sinks.Select(s => s.Ready.Task));
            Task first = await Task.WhenAny(ready, Task.WhenAll(sends)).WaitAsync(stop.Token); await first;
            if (first != ready) throw new IOException("Audio ended during startup.");
            await Task.Delay(2000, stop.Token);
            using Process self = Process.GetCurrentProcess();
            double cpuBefore = self.TotalProcessorTime.TotalMilliseconds;
            long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            long[] bytesBefore = sinks.Select(s => s.Bytes).ToArray();
            long at = Stopwatch.GetTimestamp();
            await Task.Delay(5000, stop.Token);
            double elapsed = Stopwatch.GetElapsedTime(at).TotalMilliseconds;
            self.Refresh();
            double cpu = self.TotalProcessorTime.TotalMilliseconds - cpuBefore;
            foreach (Task send in sends) if (send.IsCompleted) { await send; throw new IOException("Audio ended during measurement."); }
            if (starts != (shared ? 1 : 8)) throw new IOException("Unexpected native audio capture count.");
            result = new { Shared = shared, CaptureStarts = starts, MeasuredSeconds = Math.Round(elapsed / 1000, 3),
                CpuProcessMilliseconds = cpu, CpuTimeBelowObservedResolution = cpu == 0,
                CpuProcessPercent = cpu == 0 ? (double?)null : Math.Round(cpu / elapsed / Environment.ProcessorCount * 100, 4),
                ManagedAllocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore,
                PcmBytesByGuest = sinks.Select((s, i) => s.Bytes - bytesBefore[i]).ToArray() };
        }
        finally
        {
            await stop.CancelAsync();
            try { await Task.WhenAll(sends).WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            foreach (ByteCounter sink in sinks) sink.Dispose();
        }
        if (ended != starts) throw new IOException("A native audio capture remained active after cancellation.");
        return result;
    }

    private sealed class ByteCounter : Stream
    {
        private int header;
        private long bytes;
        internal long Bytes => Interlocked.Read(ref bytes);
        internal TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int take = Math.Min(7 - header, buffer.Length); header += take;
            Interlocked.Add(ref bytes, buffer.Length - take);
            if (header == 7) Ready.TrySetResult();
            return ValueTask.CompletedTask;
        }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).GetAwaiter().GetResult();
    }
}
