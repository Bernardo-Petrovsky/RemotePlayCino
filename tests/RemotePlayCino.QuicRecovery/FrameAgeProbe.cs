using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RemotePlay;

internal static class FrameAgeProbe
{
    internal static async Task RunAsync(string outputDirectory, int fps, int seconds, int guests)
    {
        if (fps is not (60 or 120) || seconds is < 3 or > 120 || guests is < 1 or > 3)
            throw new ArgumentException("Use 60/120 FPS, 3–120 seconds, 1–3 local viewers.");
        string output = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(output);
        if (File.Exists(Path.Combine(output, "frame-age.json"))) throw new IOException("Use a new output directory.");
        ApplicationConfiguration.Initialize();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 65));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var recorders = Enumerable.Range(0, guests).Select(_ => new FrameAgeRecorder()).ToArray();
        var clients = new List<Task>();
        var displays = new List<UiLease<RemotePlayForm>>();
        var resources = new List<PerformanceBaseline.Resources>();
        var active = new ConcurrentDictionary<int, string>();
        var encodersSeen = new ConcurrentDictionary<int, byte>();
        var decodersSeen = new ConcurrentDictionary<int, byte>();
        var rtts = new ConcurrentQueue<double>();
        string encoder = "", backend = "", decoder = "";
        ConnectionLog.Sink = line =>
        {
            Match started = Regex.Match(line, @"^(Anfitrión|Cliente) · FFmpeg iniciado; PID FFmpeg=(\d+);");
            if (started.Success)
            {
                int id = int.Parse(started.Groups[2].Value, CultureInfo.InvariantCulture);
                string role = started.Groups[1].Value == "Anfitrión" ? "encoder" : "decoder";
                active[id] = role;
                (role == "encoder" ? encodersSeen : decodersSeen)[id] = 0;
                PerformanceBaseline.ObserveProcess(id, role);
            }
            Match ended = Regex.Match(line, @"FFmpeg cerrado; PID FFmpeg=(\d+)");
            if (ended.Success) active.TryRemove(int.Parse(ended.Groups[1].Value, CultureInfo.InvariantCulture), out _);
            Match capture = Regex.Match(line, @"captura=([^;]+);");
            if (capture.Success) backend = capture.Groups[1].Value;
        };
        PerformanceBaseline.ObserveProcess(Environment.ProcessId, "probe");
        UiLease<Scene>? scene = null;
        Task host = Task.CompletedTask;
        using var certificate = RemoteSession.CreateCertificate();
        AccessCode code = AccessCode.Create(certificate);
        var port = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        const string binding = "Esperando cliente en ";
        try
        {
            scene = await StartUiAsync(() => new Scene(fps, recorders, stop), stop);
            Rectangle screen = scene.Value.ScreenBounds;
            for (int index = 0; index < guests; index++)
            {
                int guest = index;
                var display = await StartUiAsync(() =>
                {
                    var form = new RemotePlayForm(new FrameAgeViewerFixture());
                    int width = Math.Min(760, screen.Width / 2), height = Math.Min(480, screen.Height / (guests + 1));
                    var bounds = new Rectangle(screen.Right - width - 16, screen.Bottom - (guest + 1) * (height + 12), width, height);
                    form.StartFrameAgeView(recorders[guest], bounds, () => stop.Cancel());
                    return form;
                }, stop);
                displays.Add(display);
            }
            host = RemoteSession.HostAsync(IPAddress.Loopback, 0, certificate, code, status =>
            {
                if (status.StartsWith(binding, StringComparison.Ordinal)) port.TrySetResult(IPEndPoint.Parse(status[binding.Length..]).Port);
            }, _ => { }, stop.Token, codec => encoder = codec,
                new HostOptions(false, false, BandwidthMbps: 50, MaxFps: fps, Encoder: (int)VideoEncoder.Nvidia, RequireApproval: false));
            int listening = await port.Task.WaitAsync(stop.Token);
            for (int index = 0; index < guests; index++)
            {
                RemotePlayForm form = displays[index].Value;
                clients.Add(RemoteSession.ConnectAsync(IPAddress.Loopback, listening, code, () => { }, form.QueueMeasuredFrame,
                    () => null, stop.Token, videoStatus: codec => decoder = codec,
                    options: new ClientOptions(false, null, Qualities.Encode(1, fps == 60 ? 1 : 3), VideoDecoder.Nvidia,
                        NetworkStatus: (rtt, _, _) => { if (double.IsFinite(rtt) && rtt >= 0) rtts.Enqueue(rtt); },
                        GuestName: "Medicion local " + (index + 1), SendDesktopInput: false)));
            }
            Task firstFrames = Task.WhenAll(recorders.Select(r => r.FirstMatchedFrame.Task));
            Task first = await Task.WhenAny(clients.Append(host).Append(firstFrames)).WaitAsync(TimeSpan.FromSeconds(40), stop.Token);
            await first;
            if (first != firstFrames) throw new IOException("A session ended before any valid marker was decoded.");
            await Task.Delay(TimeSpan.FromSeconds(5), stop.Token);
            foreach (FrameAgeRecorder recorder in recorders) recorder.Start();
            while (rtts.TryDequeue(out _)) { }
            _ = PerformanceMetrics.Read(0, null, null, null);
            FieldInfo received = typeof(VideoFeed).GetField("receivedBytes", BindingFlags.NonPublic | BindingFlags.Static)!;
            long bytesBefore = (long)received.GetValue(null)!;
            long startedAt = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(startedAt).TotalSeconds < seconds)
            {
                long tick = Stopwatch.GetTimestamp();
                var before = PerformanceBaseline.CpuTimes();
                await Task.Delay(1000, stop.Token);
                resources.Add(await PerformanceBaseline.ReadResourcesAsync(before, tick));
                foreach (Task session in clients.Append(host))
                    if (session.IsCompleted) { await session; throw new IOException("A video session ended before the measurement."); }
            }
            double elapsed = Stopwatch.GetElapsedTime(startedAt).TotalSeconds;
            foreach (FrameAgeRecorder recorder in recorders) recorder.Stop();
            long bytesAfter = (long)received.GetValue(null)!;
            var metrics = PerformanceMetrics.Read((int)(elapsed * 1000), null, 1920, 1080);
            if (!encoder.Contains("NVIDIA NVENC", StringComparison.Ordinal) || !decoder.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Hardware encoding/decoding was not confirmed.");
            if (recorders.Any(r => !r.HasReliableCoverage))
                throw new IOException("Invalid measurement: fewer than 30 draws, less than 99% marker coverage, or invalid source clocks. Keep the test scene visible and retry in a new directory.");
            if (encodersSeen.Count != 1) throw new IOException("Identical guest profiles did not share one encoder.");
            var report = new
            {
                Schema = 1, RecordedAtUtc = DateTimeOffset.UtcNow, Fps = fps, Guests = guests,
                RequestedWidth = 1920, RequestedHeight = 1080, SourceSize = new { screen.Width, screen.Height },
                MeasuredSeconds = Math.Round(elapsed, 3), Encoder = encoder, Decoder = decoder, CaptureBackend = backend,
                LoopbackOnly = true, Clock = "Stopwatch.GetTimestamp; one process; independent source/viewer UI threads",
                Boundary = "Source GDI paint start/completion to return from the production viewer draw call",
                PhysicalScanoutMeasured = false, PerStageCaptureEncodingNetworkSplitMeasured = false,
                Source = "Deterministic animated test scene with CRC-protected pixel marker and inverse row",
                SceneTargetFps = fps, SourceAndClientOnSamePc = true, AudioAndInputEnabled = false,
                UniqueEncoderProcesses = encodersSeen.Count, UniqueDecoderProcesses = decodersSeen.Count,
                VideoPayloadMbps = Math.Round((bytesAfter - bytesBefore) * 8 / elapsed / 1_000_000, 3),
                Metrics = metrics, ControlRttMs = FrameAgeRecorder.Stats(rtts),
                Viewers = recorders.Select(r => r.Summary(elapsed)).ToArray(),
                CpuGroupPercent = FrameAgeRecorder.Stats(resources.Where(r => r.CpuTotalPercent.HasValue).Select(r => r.CpuTotalPercent!.Value)),
                GpuDevicePercent = FrameAgeRecorder.Stats(resources.Where(r => r.GpuTotalPercent.HasValue).Select(r => r.GpuTotalPercent!.Value)),
                ResourceSamples = resources,
                Limits = new[] { "Software draw completion is not physical scanout or input-to-photon latency.",
                    "Marker inspection is included in decode-to-draw; its cost is reported.",
                    "GPU samples are device-wide and include unrelated work.",
                    "Source rendering and all local decoders also consume this same PC; this is not a WAN or multi-PC capacity test." }
            };
            await File.WriteAllTextAsync(Path.Combine(output, "frame-age.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            using var csv = new StreamWriter(Path.Combine(output, "frames.csv"));
            csv.WriteLine("viewer,source_id,source_paint_ms,source_to_decoded_ms,source_to_drawn_ms,paint_complete_to_drawn_ms,decoded_to_drawn_ms,marker_read_ms");
            for (int viewer = 0; viewer < recorders.Length; viewer++)
                foreach (var row in recorders[viewer].Samples)
                    csv.WriteLine(FormattableString.Invariant($"{viewer + 1},{row.SourceId},{row.SourcePaintMs:F4},{row.SourceToDecodedMs:F4},{row.SourceToDrawnMs:F4},{row.PaintCompleteToDrawnMs:F4},{row.DecodedToDrawnMs:F4},{row.MarkerReadMs:F4}"));
            Console.WriteLine("FRAME_AGE=" + Path.Combine(output, "frame-age.json"));
        }
        catch
        {
            await File.WriteAllTextAsync(Path.Combine(output, "failure.json"), JsonSerializer.Serialize(new
            {
                Encoder = encoder, Decoder = decoder, CaptureBackend = backend,
                SourceCanvas = scene?.Value.LastPaintSize,
                Viewers = recorders.Select(r => r.Summary(1)).ToArray(),
                Diagnostics = ConnectionLog.Lines.TakeLast(15).ToArray()
            }, new JsonSerializerOptions { WriteIndented = true }));
            throw;
        }
        finally
        {
            foreach (FrameAgeRecorder recorder in recorders) recorder.Stop();
            await stop.CancelAsync();
            try { await Task.WhenAll(clients.Append(host)).WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally
            {
                foreach (var display in displays) await display.CloseAsync();
                if (scene is not null) await scene.CloseAsync();
                ConnectionLog.Sink = null;
            }
        }
    }

    private sealed class UiLease<T>(T value, Task ended) where T : Form
    {
        internal T Value { get; } = value;
        internal async Task CloseAsync()
        {
            if (!ended.IsCompleted)
            {
                try { Value.BeginInvoke(() => { Value.Close(); Application.ExitThread(); }); }
                catch (InvalidOperationException) { }
            }
            await ended.WaitAsync(TimeSpan.FromSeconds(8));
            if (Value is Scene scene) await scene.PulseStopped.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    private static Task<UiLease<T>> StartUiAsync<T>(Func<T> create, CancellationTokenSource stop) where T : Form
    {
        var ready = new TaskCompletionSource<UiLease<T>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using T form = create();
                _ = form.Handle;
                form.FormClosed += (_, _) => Application.ExitThread();
                if (form is Scene) form.Show();
                ready.TrySetResult(new(form, ended.Task));
                Application.Run(new ApplicationContext());
                ended.TrySetResult();
            }
            catch (Exception ex) { ready.TrySetException(ex); ended.TrySetException(ex); stop.Cancel(); }
        }) { IsBackground = true, Name = "RemotePlayCino frame-age UI" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }

    private sealed class Scene : Form
    {
        private const int RenderMessage = 0x8016;
        private readonly FrameAgeRecorder[] recorders;
        private readonly CancellationTokenSource stop;
        private readonly int fps;
        private int pending;
        private uint id;
        internal Rectangle ScreenBounds { get; }
        internal Task PulseStopped { get; private set; } = Task.CompletedTask;
        internal string LastPaintSize { get; private set; } = "not painted";

        internal Scene(int fps, FrameAgeRecorder[] recorders, CancellationTokenSource stop)
        {
            this.fps = fps; this.recorders = recorders; this.stop = stop;
            ScreenBounds = VideoFeed.ScreenList()[0].Bounds;
            Text = "RemotePlayCino · escena de medición local · Esc para cancelar";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Bounds = ScreenBounds;
            BackColor = Color.FromArgb(24, 32, 48);
            TopMost = true;
            DoubleBuffered = true;
            KeyPreview = true;
            KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) stop.Cancel(); };
            var cancel = new Button { Text = "Cerrar prueba", Width = 140, Height = 36,
                Left = ClientSize.Width - 160, Top = 12, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            cancel.Click += (_, _) => stop.Cancel();
            Controls.Add(cancel);
            Shown += (_, _) => { Bounds = ScreenBounds; PulseStopped = PulseAsync(Handle); };
        }

        private async Task PulseAsync(IntPtr handle)
        {
            try
            {
                using var timer = new InputPollTimer(true);
                double next = Stopwatch.GetTimestamp(), interval = Stopwatch.Frequency / (double)fps;
                while (await timer.WaitAsync(stop.Token).ConfigureAwait(false))
                {
                    long now = Stopwatch.GetTimestamp();
                    if (now < next) continue;
                    next += interval;
                    if (next < now - interval) next = now;
                    if (Interlocked.Exchange(ref pending, 1) == 0) _ = PostMessageW(handle, RenderMessage, IntPtr.Zero, IntPtr.Zero);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == RenderMessage)
            {
                Invalidate(new Rectangle(0, 0, ClientSize.Width, ClientSize.Height / 4));
                Update();
                Volatile.Write(ref pending, 0);
            }
            else base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            LastPaintSize = $"{ClientSize.Width}x{ClientSize.Height}; bounds={Bounds}; dpi={DeviceDpi}; clip={e.ClipRectangle}";
            e.Graphics.FillRectangle(Brushes.DarkSlateGray, e.ClipRectangle);
            if (!e.ClipRectangle.IntersectsWith(new Rectangle(0, 0, Width, Height / 8))) return;
            uint current = ++id;
            long started = Stopwatch.GetTimestamp();
            int bar = (int)(current % 200) * Math.Max(1, Width / 200);
            e.Graphics.FillRectangle(Brushes.Teal, bar, Height / 8, Math.Max(12, Width / 20), Height / 14);
            FrameAgeMarker.Draw(e.Graphics, ClientSize, current);
            TextRenderer.DrawText(e.Graphics, "Medición local de vídeo · escena controlada · Esc cancela", Font,
                new Point(Width / 32, Height / 100), Color.White);
            e.Graphics.Flush(System.Drawing.Drawing2D.FlushIntention.Sync);
            long completed = Stopwatch.GetTimestamp();
            foreach (FrameAgeRecorder recorder in recorders) recorder.Publish(current, started, completed);
        }

        protected override void OnFormClosed(FormClosedEventArgs e) { stop.Cancel(); base.OnFormClosed(e); }

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessageW(IntPtr window, int message, IntPtr data, IntPtr extra);
    }
}

internal sealed class FrameAgeViewerFixture;

// A test-only constructor avoids controller enumeration, update/IP lookups and user preference loading.
// QueueFrame, native window dispatch, ViewerForm and VideoSurface remain the production implementations.
internal sealed partial class RemotePlayForm
{
    internal RemotePlayForm(FrameAgeViewerFixture fixture)
    {
        settingsPath = Path.Combine(AppContext.BaseDirectory, "unused-frame-age-profile.json");
        playHostNotice = _ => { };
        ShowInTaskbar = false;
        video.Presented += () => { framesPresented++; PerformanceMetrics.RecordDisplayed(); };
        FormClosed += (_, _) => { viewer?.Dispose(); video.Dispose(); };
    }

    internal void StartFrameAgeView(FrameAgeRecorder recorder, Rectangle bounds, Action cancel)
    {
        _ = Handle;
        ObserveFrameTiming(recorder.Decoded, recorder.Drawn);
        OpenViewer();
        viewer!.StartPosition = FormStartPosition.Manual;
        viewer.Bounds = bounds;
        viewer.TopMost = true;
        viewer.Text = "RemotePlayCino · visor de medición local";
        viewer.FormClosed += (_, _) => cancel();
        viewer.KeyPreview = true;
        viewer.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) cancel(); };
        // The viewer stays below the marker. Excluding windows would change the desktop capture under test.
    }

    internal void QueueMeasuredFrame(VideoFrame frame) => QueueFrame(frame);

}
