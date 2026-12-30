using System.Net;
using System.Net.Sockets;
using System.Net.Quic;
using System.Net.Security;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Collections.Concurrent;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RemotePlay;

internal static partial class QuicRecoveryProbe
{
    private const long Replacement = 0x53525031;
    private static readonly MethodInfo Pump = typeof(VideoFeed).GetMethod("CopyToDecoderAsync", BindingFlags.NonPublic | BindingFlags.Static)!;

    private static async Task<int> Main(string[] args)
    {
        if (args is ["--eight-memory", var localPort, var length])
            return await EightSoak(int.Parse(localPort), int.Parse(length), memoryOnly: true);
        if (args is ["--eight-soak", var port, var duration])
            return await EightSoak(int.Parse(port), int.Parse(duration));
        if (args is ["--input-recovery"])
        {
            await InputRecoveryAsync();
            return 0;
        }
        if (args is ["--audio-optimization", string audioOutput])
        {
            try { await AudioOptimizationProbe.RunAsync(audioOutput); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL audio optimization: " + ex); return 1; }
        }
        if (args.Length >= 2 && args[0] == "--frame-age")
        {
            try
            {
                await FrameAgeProbe.RunAsync(args[1], args.Length > 2 ? int.Parse(args[2]) : 120,
                    args.Length > 3 ? int.Parse(args[3]) : 20, args.Length > 4 ? int.Parse(args[4]) : 1);
                return 0;
            }
            catch (Exception ex) { Console.WriteLine("FAIL frame-age: " + ex); return 1; }
        }
        if (args is ["--baseline", string output])
        {
            try { await PerformanceBaseline.RunAsync(output); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL baseline: " + ex); return 1; }
        }
        if (args is ["--compare-capture"])
        {
            try { await CaptureComparisonAsync(); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL compare capture: " + ex); Console.WriteLine(string.Join(Environment.NewLine, ConnectionLog.Lines)); return 1; }
        }
        if (args is ["--reconnect-ui"])
        {
            try { await ReconnectUiAsync(); Console.WriteLine("PASS El mismo visor recuperó video tras tres cortes del anfitrión"); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL visor durante reconexión: " + ex); Console.WriteLine(string.Join(Environment.NewLine, ConnectionLog.Lines)); return 1; }
        }
        if (args is ["--performance-ui"])
        {
            try { await TestPerformanceUiAsync(); Console.WriteLine("PASS Panel y solicitud de acceso minimizada"); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL UI: " + ex); return 1; }
        }
        if (args is ["--guest-performance"])
        {
            try { await GuestPerformanceAsync(); Console.WriteLine("PASS Métricas de invitado y ping por QUIC"); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL métricas de invitado: " + ex); return 1; }
        }
        if (args is ["--decoder-mode", string mode] && Enum.TryParse(mode, out VideoDecoder decoder))
        {
            try { await DecoderAndEncoderAsync(decoder, VideoEncoder.Nvidia, false); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL decodificador: " + ex); return 1; }
        }
        if (args is ["--amd-host-unavailable"])
        {
            try { await DecoderAndEncoderAsync(VideoDecoder.Automatic, VideoEncoder.Amd, true); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL AMD AMF: " + ex); return 1; }
        }
        if (args is ["--three-guests"])
        {
            try { LocalStreamPriority.SetEnabled(true); await ThreeGuestsAsync(); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL tres invitados: " + ex); return 1; }
            finally { LocalStreamPriority.SetEnabled(false); }
        }
        if (args is ["--guest-resumption"])
        {
            try { await GuestResumptionAsync(); Console.WriteLine("PASS Reanudación legítima y revocación tras expulsar"); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL reanudación: " + ex); return 1; }
        }
        if (args is ["--connection-errors"])
        {
            try { await ConnectionErrorsAsync(); Console.WriteLine("PASS Causas de fallo, recuento de intentos y CSV sin datos privados"); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL errores de conexión: " + ex); return 1; }
        }
        if (args is ["--quic-auto-csv", string directory])
        {
            try { await AutoQuicCsvAsync(directory); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL CSV automático: " + ex); return 1; }
        }
        if (args.Length >= 2 && args[0] == "--cadence")
        {
            try { await CadenceAsync(int.Parse(args[1]), args.Length > 2 ? args[2] : null); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL cadence: " + ex); Console.WriteLine(string.Join(Environment.NewLine, ConnectionLog.Lines)); return 1; }
        }
        if (args.Length == 1 && args[0] == "--awake")
        {
            try { await PowerLifecycleAsync(); Console.WriteLine("PASS Solicitudes reales de energía, sesiones simultáneas y liberación entre hilos"); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL awake: " + ex.Message); return 1; }
        }
        if (args.Length == 2 && args[0] is "--soak" or "--soak-steady")
        {
            try { await SoakAsync(int.Parse(args[1]), args[0] == "--soak"); return 0; }
            catch (Exception ex)
            {
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { Event = "FAIL", Error = ex.ToString(), Diagnostics = ConnectionLog.Lines.ToArray() }));
                return 1;
            }
        }
        if (args.Length == 1 && args[0] is "--host-recovery" or "--capture-recovery")
        {
            try { await HostRecoveryAsync(args[0] == "--capture-recovery"); Console.WriteLine("PASS Recuperación real del emisor y mismo QUIC sin cambiar el perfil"); return 0; }
            catch (Exception ex) { Console.WriteLine("FAIL host recovery: " + ex); Console.WriteLine(string.Join(Environment.NewLine, ConnectionLog.Lines)); return 1; }
        }
        if (args.Length == 6 && args[0] == "--decode")
        {
            try
            {
                await DecodeClipAsync(args[1], int.Parse(args[2]), int.Parse(args[3]), int.Parse(args[4]),
                    Enum.Parse<VideoDecoder>(args[5]));
                return 0;
            }
            catch (Exception ex) { Console.WriteLine("FAIL decode: " + ex); return 1; }
        }
        Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "Datos"));
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "Datos", ".perfil-portatil"), "Isolated QUIC tests");
        int failed = 0;
        foreach ((string name, Func<Task> test) in new (string, Func<Task>)[]
        {
            ("Un reinicio QUIC interrumpe la entrada de decoder bloqueada", ResetDuringDecoderStallAsync),
            ("El flujo normal conserva todos los bytes", HealthyTransferAsync),
            ("El cierre 8x8 distingue un reinicio previsto de un corte real", SoakShutdownRegressionAsync),
            ("La cancelación libera una entrada de decoder bloqueada", CancelAsync),
            ("El registro distingue decoder bloqueado de espera de red", DiagnoseDecoderAsync),
            ("Una pausa de recepción se recupera sin alterar los bytes", PauseNetworkAsync),
            ("La recuperación tiene límite y se restablece tras un tramo estable", RecoveryBudgetAsync)
        })
        {
            try { ConnectionLog.Lines.Clear(); await test(); Console.WriteLine("PASS " + name); }
            catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message); }
        }
        return failed == 0 ? 0 : 1;
    }

    private static Task ReconnectUiAsync()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            ApplicationConfiguration.Initialize();
            using var form = new RemotePlayForm(Path.Combine(AppContext.BaseDirectory, "preferencias-reconexion-prueba.json"), _ => { });
            form.WindowState = FormWindowState.Minimized;
            form.Shown += async (_, _) =>
            {
                using var awake = SessionPower.Acquire("prueba de reconexión");
                using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(110));
                using var certificate = RemoteSession.CreateCertificate();
                var code = AccessCode.Create(certificate);
                const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                const string binding = "Esperando cliente en ";
                CancellationTokenSource? hostStop = null;
                Task host = Task.CompletedTask;
                Exception? failure = null;

                T Read<T>(string name) => (T)typeof(RemotePlayForm).GetField(name, fields)!.GetValue(form)!;

                async Task Until(Func<bool> ready, string stage)
                {
                    long start = Stopwatch.GetTimestamp();
                    while (!ready())
                    {
                        if (Stopwatch.GetElapsedTime(start) > TimeSpan.FromSeconds(22))
                            throw new TimeoutException(stage);
                        await Task.Delay(60, bound.Token);
                    }
                }

                async Task<int> StartHost(int port)
                {
                    var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                    hostStop = CancellationTokenSource.CreateLinkedTokenSource(bound.Token);
                    CancellationToken token = hostStop.Token;
                    host = Task.Run(() => RemoteSession.HostAsync(IPAddress.Loopback, port, certificate, code, status =>
                    {
                        if (status.StartsWith(binding, StringComparison.Ordinal))
                            ready.TrySetResult(IPEndPoint.Parse(status[binding.Length..]).Port);
                    }, _ => { }, token, _ => { }, new HostOptions(false, false, BandwidthMbps: 50,
                        MaxFps: 120, Encoder: (int)VideoEncoder.Nvidia)), token);
                    if (await Task.WhenAny(ready.Task, host).WaitAsync(bound.Token) == host)
                        await host;
                    return await ready.Task.WaitAsync(bound.Token);
                }

                async Task StopHost()
                {
                    if (hostStop is null) return;
                    await hostStop.CancelAsync();
                    await host.WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext |
                        ConfigureAwaitOptions.SuppressThrowing);
                    hostStop.Dispose();
                    hostStop = null;
                }

                bool HasVideo() => Read<bool>("clientConnected") &&
                    Read<Label>("clientVideo").Text.Contains("1920 × 1080", StringComparison.Ordinal);

                try
                {
                    int port = await StartHost(0);
                    Console.WriteLine("Anfitrión inicial listo.");
                    Read<TextBox>("clientAddress").Text = "127.0.0.1";
                    Read<NumericUpDown>("clientPort").Value = port;
                    Read<TextBox>("clientCode").Text = code.ToString();
                    Read<ComboBox>("clientResolution").SelectedIndex = 1;
                    Read<ComboBox>("clientFps").SelectedIndex = 3;
                    Read<ComboBox>("clientDecoder").SelectedIndex = (int)VideoDecoder.Nvidia;
                    Read<CheckBox>("clientAudio").Checked = false;
                    Read<CheckBox>("clientInput").Checked = false;
                    Task client = (Task)typeof(RemotePlayForm).GetMethod("StartClientAsync", fields)!.Invoke(form, [false])!;
                    typeof(RemotePlayForm).GetField("clientTask", fields)!.SetValue(form, client);
                    await Until(HasVideo, "El visor no presentó el video inicial.");
                    Form viewer = Read<Form>("viewer");
                    var audio = Read<ClientAudioLevel>("clientAudioLevel");
                    var slider = Descendants(viewer).OfType<TrackBar>().Single();
                    slider.Value = 35;
                    var mute = Descendants(viewer).OfType<Button>().Single(button => button.Text == "Silenciar");
                    mute.PerformClick();
                    Require(audio.Volume == 35 && audio.Muted, "No se aplicó el volumen y silencio.");
                    int[] previous = OwnedFFmpeg();
                    Require(previous.Length == 2, "Debe haber un codificador y un decodificador.");
                    Console.WriteLine("Visor inicial con video; 2 FFmpeg.");

                    for (int cycle = 1; cycle <= 3; cycle++)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(6), bound.Token);
                        int logOffset = ConnectionLog.Lines.Count;
                        long cut = Stopwatch.GetTimestamp();
                        await StopHost();
                        await Until(() => ConnectionLog.Lines.Skip(logOffset).Any(line =>
                            line.Contains("Reconectando (2/5)", StringComparison.Ordinal)),
                            "No hubo un segundo intento con el anfitrión caído.");
                        Require(ReferenceEquals(viewer, Read<Form?>("viewer")) && !viewer.IsDisposed && viewer.Visible,
                            "Se cerró el visor mientras el anfitrión estaba caído.");
                        await Until(() => OwnedFFmpeg().Length == 0, "Quedó FFmpeg durante el corte.");
                        await StartHost(port);
                        await Until(HasVideo, "El visor no presentó video del anfitrión recuperado.");
                        Require(ReferenceEquals(viewer, Read<Form?>("viewer")) && !viewer.IsDisposed,
                            "La reconexión abrió otro visor.");
                        Require(audio.Volume == 35 && audio.Muted && slider.Value == 35, "El volumen cambió.");
                        int[] current = OwnedFFmpeg();
                        Require(current.Length == 2 && !current.Intersect(previous).Any(), "Se acumularon FFmpeg antiguos.");
                        previous = current;
                        Console.WriteLine($"Ciclo {cycle}: mismo visor, video recuperado en {Stopwatch.GetElapsedTime(cut).TotalSeconds:0.0} s, 0 FFmpeg durante corte y 2 al regresar.");
                    }
                    Read<CancellationTokenSource>("clientStop").Cancel();
                    await Read<Task>("clientTask").WaitAsync(bound.Token);
                    await StopHost();
                    await Until(() => OwnedFFmpeg().Length == 0, "Quedó FFmpeg al desconectar.");
                    Console.WriteLine("Desconexión final: 0 FFmpeg.");
                }
                catch (Exception error) { failure = error; }
                finally
                {
                    if (Read<CancellationTokenSource?>("clientStop") is { } stop)
                        await stop.CancelAsync();
                    await StopHost();
                    try { await Read<Task>("clientTask").WaitAsync(TimeSpan.FromSeconds(8)); }
                    catch (Exception error) { failure ??= error; }
                    if (failure is null) completion.TrySetResult();
                    else completion.TrySetException(failure);
                    Application.ExitThread();
                }
            };
            Application.Run(form);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(125));
    }

    private static int[] OwnedFFmpeg()
    {
        var children = new List<int>();
        foreach (Process process in Process.GetProcessesByName("ffmpeg"))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) == true)
                        children.Add(process.Id);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                { /* Process exited. */ }
            }
        }
        return [.. children];
    }

    private static async Task DecoderAndEncoderAsync(VideoDecoder decoder, VideoEncoder encoder, bool expectUnavailable)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        using var certificate = RemoteSession.CreateCertificate();
        var code = AccessCode.Create(certificate);
        var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        const string binding = "Esperando cliente en ";
        Task host = RemoteSession.HostAsync(IPAddress.Loopback, 0, certificate, code, status =>
        {
            if (status.StartsWith(binding, StringComparison.Ordinal))
                ready.TrySetResult(IPEndPoint.Parse(status[binding.Length..]).Port);
        }, _ => { }, stop.Token, _ => { }, new HostOptions(false, false, BandwidthMbps: 50, MaxFps: 120, Encoder: (int)encoder));
        Task? client = null;
        string? decoderLabel = null;
        int frames = 0;
        var clock = new Stopwatch();
        var rate = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            int port = await ready.Task.WaitAsync(deadline.Token);
            client = RemoteSession.ConnectAsync(IPAddress.Loopback, port, code, () => { }, frame =>
            {
                using (frame) Require(frame.Size == new Size(1920, 1080), "Resolución incorrecta.");
                int total = Interlocked.Increment(ref frames);
                if (total == 120) clock.Start();
                if (total == 720) rate.TrySetResult(600 / clock.Elapsed.TotalSeconds);
            }, () => null, stop.Token, name => decoderLabel = name,
                new ClientOptions(false, null, Qualities.Encode(1, 3), decoder));
            if (expectUnavailable)
            {
                await client.WaitAsync(deadline.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                while (!ConnectionLog.Lines.Any(line => line.Contains("No se pudo iniciar AMD AMF", StringComparison.Ordinal)))
                    await Task.Delay(40, deadline.Token);
                Require(frames == 0 && decoderLabel is null, "La opción AMD explícita cayó a JPEG u otro codificador.");
                Console.WriteLine("PASS AMD AMF sin Radeon: error claro y sin degradación silenciosa.");
                return;
            }

            Task first = await Task.WhenAny(rate.Task, client).WaitAsync(deadline.Token);
            if (first == client) await client;
            double fps = await rate.Task.WaitAsync(deadline.Token);
            string expected = decoder == VideoDecoder.D3d11 ? "D3D11 por hardware" : "NVIDIA NVDEC";
            Require(decoderLabel == $"H.264 · {expected}", $"El visor anunció {decoderLabel}.");
            Require(fps >= 105, $"El decodificador no sostuvo el perfil ({fps:0.0} FPS).");
            Console.WriteLine(FormattableString.Invariant($"PASS {decoder}: {decoderLabel}; 1080p/120 FPS/50 Mbps; {fps:0.0} FPS decodificados."));
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(host, client ?? Task.CompletedTask).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }


    private static async Task CaptureComparisonAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var hostStop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        using var certificate = RemoteSession.CreateCertificate();
        var code = AccessCode.Create(certificate);
        var port = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new HostOptions(false, false, BandwidthMbps: 50, MaxFps: 120,
            Encoder: (int)VideoEncoder.Nvidia, Capture: NvidiaCapture.GraphicsCapture);
        var live = new LiveHostSettings(options);
        const string binding = "Esperando cliente en ";
        Task host = RemoteSession.HostAsync(IPAddress.Loopback, 0, certificate, code, status =>
        {
            if (status.StartsWith(binding, StringComparison.Ordinal))
                port.TrySetResult(IPEndPoint.Parse(status[binding.Length..]).Port);
        }, _ => { }, hostStop.Token, _ => { }, live.Current.Options);
        var clients = new Task[2];
        int[] frames = new int[2];

        int[] Children()
        {
            var children = new List<int>();
            foreach (Process process in Process.GetProcessesByName("ffmpeg"))
            {
                using (process)
                {
                    try
                    {
                        if (process.MainModule?.FileName.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) == true)
                            children.Add(process.Id);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    { /* The process exited during enumeration. */ }
                }
            }
            return [.. children];
        }

        async Task WaitForChildren(int expected)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            wait.CancelAfter(TimeSpan.FromSeconds(5));
            while (!wait.IsCancellationRequested)
            {
                if (Children().Length == expected)
                    return;
                await Task.Delay(50);
            }
            throw new InvalidOperationException($"Esperados {expected} FFmpeg; aún activos: {string.Join(", ", Children())}.");
        }

        try
        {
            int listening = await port.Task.WaitAsync(timeout.Token);
            for (int iteration = 0; iteration < 2; iteration++)
            {
                using var clientStop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                try
                {
                    for (int index = 0; index < clients.Length; index++)
                    {
                        int guest = index;
                        clients[index] = RemoteSession.ConnectAsync(IPAddress.Loopback, listening, code, () => { },
                            frame =>
                            {
                                using (frame)
                                {
                                    Require(frame.Size == new Size(1920, 1080), "Cambió la resolución negociada.");
                                    Interlocked.Increment(ref frames[guest]);
                                }
                            }, () => null, clientStop.Token, options: new ClientOptions(false, null,
                                Qualities.Encode(1, 3), VideoDecoder.Nvidia, GuestName: $"Prueba {index}"));
                    }

                    foreach (NvidiaCapture capture in iteration == 0
                        ? new[] { NvidiaCapture.GraphicsCapture, NvidiaCapture.DesktopDuplication }
                        : new[] { NvidiaCapture.DesktopDuplication, NvidiaCapture.GraphicsCapture })
                    {
                        string backend = capture == NvidiaCapture.GraphicsCapture ? "gfxcapture" : "ddagrab";
                        live.Apply(options with { Capture = capture });
                        int[] before = frames.Select((_, index) => Volatile.Read(ref frames[index])).ToArray();
                        await Task.Delay(TimeSpan.FromSeconds(5), timeout.Token);
                        foreach (Task client in clients)
                            if (client.IsCompleted) await client;
                        Require(frames.Select((_, index) => Volatile.Read(ref frames[index]) - before[index]).All(count => count > 0),
                            "Algún invitado se quedó sin video.");
                        Require(ConnectionLog.Lines.Last(line => line.Contains("Anfitrión · FFmpeg iniciado"))
                            .Contains($"captura={backend};", StringComparison.Ordinal), "El backend de captura no coincide.");
                        await WaitForChildren(3);
                        before = frames.Select((_, index) => Volatile.Read(ref frames[index])).ToArray();
                        _ = PerformanceMetrics.Read(0, null, null, null);
                        long started = Stopwatch.GetTimestamp();
                        await Task.Delay(TimeSpan.FromSeconds(12), timeout.Token);
                        TimeSpan elapsed = Stopwatch.GetElapsedTime(started);
                        var metrics = PerformanceMetrics.Read((int)elapsed.TotalMilliseconds, null, 1920, 1080);
                        foreach (Task client in clients)
                            if (client.IsCompleted) await client;
                        double[] fps = frames.Select((_, index) =>
                            Math.Round((Volatile.Read(ref frames[index]) - before[index]) / elapsed.TotalSeconds, 1)).ToArray();
                        int children = Children().Length;
                        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                        {
                            Backend = backend, Round = iteration + 1, At = DateTimeOffset.Now,
                            GapsAtLeast50Ms = metrics.CaptureGaps, MaxGapMs = metrics.PeakEncoderOutputGapMs,
                            HostFps = Math.Round(metrics.Encoded / elapsed.TotalSeconds, 1), DecodedFps = fps,
                            FFmpeg = children, metrics.SendStalls
                        }));
                        Require(children == 3, "Quedó un proceso FFmpeg de un canal anterior.");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Fallo antes de cerrar los clientes: {ex.Message}");
                    throw;
                }
                finally
                {
                    await clientStop.CancelAsync();
                    await Task.WhenAll(clients.Where(client => client is not null)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    await WaitForChildren(0);
                    Console.WriteLine($"FFmpeg tras desconectar ambos invitados: {Children().Length}");
                }
            }
        }
        finally
        {
            await hostStop.CancelAsync();
            await host.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static async Task ThreeGuestsAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        using var hostStop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        using var clientStop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        using var certificate = RemoteSession.CreateCertificate();
        var code = AccessCode.Create(certificate);
        var listening = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var guests = new System.Collections.Concurrent.ConcurrentDictionary<string, GuestSession>();
        const string binding = "Esperando cliente en ";
        Task host = RemoteSession.HostAsync(IPAddress.Loopback, 0, certificate, code, status =>
        {
            if (status.StartsWith(binding, StringComparison.Ordinal))
                listening.TrySetResult(IPEndPoint.Parse(status[binding.Length..]).Port);
        }, _ => { }, hostStop.Token, _ => { },
            new HostOptions(false, false, BandwidthMbps: 50, MaxFps: 120, Encoder: 1),
            guests: (guest, joined) => { if (joined) guests.TryAdd(guest.Name, guest); });
        Task[] clients = [];
        int[] decoded = new int[3];
        try
        {
            int port = await listening.Task.WaitAsync(deadline.Token);
            clients = Enumerable.Range(0, decoded.Length).Select(index => RemoteSession.ConnectAsync(
                IPAddress.Loopback, port, code, () => { }, frame =>
                {
                    using (frame)
                        Require(frame.Size == new Size(1920, 1080), "El perfil cambió de resolución.");
                    Interlocked.Increment(ref decoded[index]);
                }, () => null, clientStop.Token, options: new ClientOptions(false, null, Qualities.Encode(1, 3),
                    VideoDecoder.Nvidia, GuestName: $"Prueba {index}"))).ToArray();
            while (guests.Count < 3 || decoded.Any(frames => frames < 120))
            {
                foreach (Task client in clients)
                    if (client.IsCompleted) await client;
                await Task.Delay(100, deadline.Token);
            }

            foreach (GuestSession guest in guests.Values) guest.TakeSentFps(TimeSpan.FromSeconds(1));
            int[] before = [.. decoded];
            long start = Stopwatch.GetTimestamp();
            await Task.Delay(TimeSpan.FromSeconds(12), deadline.Token);
            TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
            double[] renderRate = [.. decoded.Select((frames, index) => (frames - before[index]) / elapsed.TotalSeconds)];
            double?[] sendRate = [.. guests.OrderBy(pair => pair.Key).Select(pair => pair.Value.TakeSentFps(elapsed))];
            int encoders = ConnectionLog.Lines.Count(line => line.Contains("Anfitrión · FFmpeg iniciado"));
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { Encoders = encoders, DecodedFps = renderRate, SentFps = sendRate }));
            Require(encoders == 1, $"Se iniciaron {encoders} codificadores para el mismo perfil.");
            Require(sendRate.All(fps => fps is >= 110 and <= 130), "El anfitrión no sostuvo la salida para los tres invitados.");
            Require(renderRate.All(fps => fps >= 105), "Un decodificador local cayó por debajo de 105 FPS.");
        }
        finally
        {
            await clientStop.CancelAsync();
            await hostStop.CancelAsync();
            await Task.WhenAll(clients.Append(host)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static Task TestPerformanceUiAsync()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                ApplicationConfiguration.Initialize();
                var notices = new List<HostNotice>();
                using var form = new RemotePlayForm(Path.Combine(AppContext.BaseDirectory, "preferencias-prueba.json"), notices.Add);
                form.WindowState = FormWindowState.Minimized;
                _ = form.Handle;
                PerformanceMetrics.RecordEncoded(TimeSpan.FromMilliseconds(12));
                typeof(RemotePlayForm).GetMethod("RefreshPerformance", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(form, [1000, new Size(1920, 1080), 1.2]);
                Control button = Descendants(form).Single(control => control is Button && control.Text == "Exportar diagnóstico");
                Require(button.Enabled, "El informe no se habilitó con una muestra.");
                Require(Descendants(form).Any(control => control is Label && control.Text.Contains("Codificados H.264")),
                    "El panel no mostró las muestras.");

                using var guestStop = new CancellationTokenSource();
                var guest = new GuestSession("Invitado de prueba", "equipo de prueba", GuestDevices.None, false, true,
                    guestStop, supportsPerformance: true, approvalPrompted: true);
                guest.MarkConnected();
                guest.ReportPerformance(new GuestPerformance(118, 8, Stopwatch.GetTimestamp()));
                var setGuest = typeof(RemotePlayForm).GetMethod("SetGuest", BindingFlags.Instance | BindingFlags.NonPublic)!;
                setGuest.Invoke(form, [guest, true]);
                Require(Descendants(form).Any(control => control is Label && control.Text.Contains("118 FPS")) &&
                    Descendants(form).Any(control => control is Label && control.Text.StartsWith("Tiempo conectado ·")),
                    "La tarjeta no mostró los FPS y el tiempo de conexión.");

                var requested = Qualities.Decode(Qualities.Encode(1, 3));
                var applied = Qualities.Limit(requested, 50, 60);
                guest.SetVideoProfile(requested, applied);
                guest.ReportPerformance(new GuestPerformance(118, 8, Stopwatch.GetTimestamp() - 10 * Stopwatch.Frequency));
                guest.ReportPerformance(new GuestPerformance(61, null, Stopwatch.GetTimestamp()));
                var refreshGuests = typeof(RemotePlayForm).GetMethod("RefreshGuestPerformance", BindingFlags.Instance | BindingFlags.NonPublic)!;
                refreshGuests.Invoke(form, null);
                Require(Descendants(form).Any(control => control is Label && control.Text.Contains("ms (última) · 61 FPS")),
                    "Una muestra sin latencia borró el último RTT válido.");
                Require(Descendants(form).Any(control => control is Label && control.Text.Contains("1080p · 60 FPS · 25 Mbps · pidió 120 FPS")),
                    "La tarjeta no explicó el límite activo de FPS.");
                guest.ReportPerformance(new GuestPerformance(119, 7, Stopwatch.GetTimestamp()));
                guest.SetVideoProfile(requested, requested);
                refreshGuests.Invoke(form, null);
                Require(Descendants(form).Any(control => control is Label && control.Text == $"Red {7.0:0.0} ms · 119 FPS") &&
                    Descendants(form).Any(control => control is Label && control.Text == "Perfil 1080p · 120 FPS · 50 Mbps"),
                    "La tarjeta mantuvo la latencia o el límite anteriores después de actualizarse.");

                using var stop = new CancellationTokenSource();
                Task<bool> approval = (Task<bool>)typeof(RemotePlayForm).GetMethod("AskApprovalAsync",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, ["Prueba", "127.0.0.1", stop.Token])!;
                var timeout = Stopwatch.StartNew();
                while (form.OwnedForms.Length == 0 && timeout.Elapsed < TimeSpan.FromSeconds(2))
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Require(form.OwnedForms.Any(dialog => dialog.Text.Contains("Solicitud de acceso")) && !approval.IsCompleted,
                    "La solicitud minimizada no quedó pendiente.");
                stop.Cancel();
                while ((!approval.IsCompleted || form.OwnedForms.Length > 0) && timeout.Elapsed < TimeSpan.FromSeconds(4))
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Require(approval.IsCompleted && !approval.GetAwaiter().GetResult(), "No se rechazó la solicitud cancelada.");
                Require(form.OwnedForms.Length == 0, "La solicitud cancelada no se cerró.");
                setGuest.Invoke(form, [guest, false]);
                var autoGuest = new GuestSession("Invitado directo", "equipo de prueba", GuestDevices.None, false, true, guestStop);
                setGuest.Invoke(form, [autoGuest, true]);
                autoGuest.KickAsync().GetAwaiter().GetResult();
                setGuest.Invoke(form, [autoGuest, false]);
                setGuest.Invoke(form, [autoGuest, false]);
                Require(notices.SequenceEqual([HostNotice.JoinRequest, HostNotice.Disconnected, HostNotice.JoinRequest, HostNotice.Expelled]),
                    "Los avisos de aprobación, desconexión y expulsión no coincidieron con los eventos.");

                var sounds = new HashSet<string>();
                foreach (HostNotice notice in Enum.GetValues<HostNotice>())
                {
                    byte[] wave = HostNotificationAudio.BuildWave(notice);
                    using var stream = new MemoryStream(wave);
                    using var reader = new NAudio.Wave.WaveFileReader(stream);
                    Require(reader.WaveFormat.Channels == 1 && reader.WaveFormat.BitsPerSample == 16 &&
                        reader.TotalTime.TotalMilliseconds is > 200 and < 400,
                        "El sonido de un aviso no tiene el formato o duración previstos.");
                    Require(sounds.Add(Convert.ToHexString(SHA256.HashData(wave))), "Dos avisos tienen el mismo audio.");
                }
                completion.TrySetResult();
            }
            catch (Exception error) { completion.TrySetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    private static IEnumerable<Control> Descendants(Control control) =>
        control.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(Descendants(child)));

    private static async Task InputRecoveryAsync()
    {
        // Real loopback QUIC, with no screen capture, hardware or injected input.
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var pauses = new ConcurrentBag<double>();
        await Task.WhenAll(Enumerable.Range(0,8).Select(RunGuestAsync));
        var sorted = pauses.Order().ToArray();
        Require(sorted.Length == 104, "Faltan conexiones recuperadas.");
        Console.WriteLine($"PASS {sorted.Length} QUIC sessions, 8 guests, pause ms: median={sorted[52]:F1}, p95={sorted[98]:F1}, max={sorted[^1]:F1}");

        async Task RunGuestAsync(int id)
        {
            for (int round=0; round<13; ++round)
            {
                await using var pair = await Pair.CreateAsync("remote-play/9");
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
                stop.CancelAfter(TimeSpan.FromSeconds(8));
                var guest = new GuestSession($"P{id}", "local", GuestDevices.Keyboard, true, true, stop);
                var paused = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
                guest.Revoked += mask => { if (mask.HasFlag(GuestDevices.Keyboard)) paused.TrySetResult(Stopwatch.GetTimestamp()); };
                await using var tx = await pair.Client.OpenOutboundStreamAsync(QuicStreamType.Bidirectional, stop.Token);
                var packet = new byte[PadWire.ClientPacketSize(true,true)];
                var echo = new byte[PadWire.HostReplySize(true)];
                BinaryPrimitives.WriteInt64LittleEndian(packet.AsSpan(PadState.PacketSize), 1);
                await tx.WriteAsync(packet,stop.Token);
                await using var rx = await pair.Server.AcceptInboundStreamAsync(stop.Token);
                Task host = RemoteSession.ReceivePadAsync(rx, _ => {}, stop.Token, new IdleTracker(0), true,true,guest,true);
                try
                {
                    await tx.ReadExactlyAsync(echo, stop.Token);
                    Require(PadWire.ReadReply(echo).Stamp == 1, "Falta el primer eco.");
                    long start = Stopwatch.GetTimestamp();
                    // A partial frame must not extend the deadline or disconnect the stream.
                    BinaryPrimitives.WriteInt64LittleEndian(packet.AsSpan(PadState.PacketSize), 2);
                    await tx.WriteAsync(packet.AsMemory(0,5), stop.Token);
                    long at = await paused.Task.WaitAsync(stop.Token);
                    double ms = Stopwatch.GetElapsedTime(start, at).TotalMilliseconds;
                    Require(ms is > 0 and < 1000 && !host.IsCompleted, "Pausa sin recuperar.");
                    await tx.WriteAsync(packet.AsMemory(5), stop.Token);
                    await tx.ReadExactlyAsync(echo, stop.Token);
                    Require(PadWire.ReadReply(echo).Stamp == 2 && !guest.InputPaused, "No se reanudo el canal original.");
                    pauses.Add(ms);
                }
                finally
                {
                    await stop.CancelAsync();
                    await host.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    Require(host.IsCompleted, "Quedo un canal abierto.");
                }
            }
        }
    }

    private static async Task GuestPerformanceAsync()
    {
        await TestProtocolAsync("remote-play/9", supportsPerformance: true, motion: true);
        await TestProtocolAsync("remote-play/8", supportsPerformance: true, motion: true);
        await TestProtocolAsync("remote-play/7", supportsPerformance: true, motion: false);
        await TestProtocolAsync("remote-play/6", supportsPerformance: false, motion: false);
        Require(GuestPerformance.Decode(long.MinValue) is null && GuestPerformance.Decode(-2402) is null,
            "Se aceptó una muestra fuera del rango permitido.");

        static async Task TestProtocolAsync(string protocol, bool supportsPerformance, bool motion)
        {
            await using var pair = await Pair.CreateAsync(protocol);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            await using var outgoing = await pair.Client.OpenOutboundStreamAsync(QuicStreamType.Bidirectional, stop.Token);
            var sample = new GuestPerformance(118.4, 8.2, Stopwatch.GetTimestamp());
            var guest = new GuestSession("Prueba", "local", GuestDevices.None, false, true, stop,
                supportsPerformance: supportsPerformance);
            Func<GuestPerformance?>? performance = supportsPerformance ? () => sample : null;
            var movement = new MotionSample(16, 0, 0, 0, 8192, 0);
            Task send = RemoteSession.SendPadAsync(outgoing, () => null, stop.Token, true, true,
                performance, motion, () => movement);
            await using var incoming = await pair.Server.AcceptInboundStreamAsync(stop.Token);
            Task receive = RemoteSession.ReceivePadAsync(incoming, _ => { }, stop.Token,
                new IdleTracker(0), true, true, guest, motion);
            try
            {
                var echo = new byte[PadWire.HostReplySize(motion)];
                await outgoing.ReadExactlyAsync(echo, stop.Token);
                Require(BinaryPrimitives.ReadInt64LittleEndian(echo) > 0, "El ping dejó de recibir su eco.");
                if (supportsPerformance)
                {
                    while (guest.Performance is null)
                        await Task.Delay(20, stop.Token);
                    Require(guest.Performance is { Fps: 118.4, RttMs: 8.2 }, "Los valores recibidos no coinciden.");
                }
                else
                    Require(guest.Performance is null, "Un cliente antiguo no debe anunciar métricas.");
            }
            finally
            {
                await stop.CancelAsync();
                await Task.WhenAll(send, receive).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private static async Task GuestResumptionAsync()
    {
        var approvals = new GuestResumption();
        using var cert = RemoteSession.CreateCertificate();
        AccessCode code = AccessCode.Create(cert);
        byte[] first = await ConnectAsync("remote-play/9", GuestResumption.EmptyTicket.ToArray(), true, true, false);
        byte[] resumed = await ConnectAsync("remote-play/9", first, false, true, true);
        await ConnectAsync("remote-play/9", resumed, true, false, false);
        byte[] newApproval = await ConnectAsync("remote-play/9", resumed, true, true, false);
        await ConnectAsync("remote-play/9", first, true, false, false);
        await ConnectAsync("remote-play/9", newApproval, false, true, false);
        await ConnectAsync("remote-play/8", [], true, true, false);
        await ConnectAsync("remote-play/8", [], true, false, false);
        await ReplaceDeadConnectionAsync(approvals, code);

        async Task<byte[]> ConnectAsync(string protocol, byte[] presented, bool expectPrompt, bool admit, bool kick)
        {
            await using var pair = await Pair.CreateAsync(protocol);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            using var slots = new SemaphoreSlim(GuestSession.Limit, GuestSession.Limit);
            var attached = new TaskCompletionSource<GuestSession>(TaskCreationOptions.RunContinuationsAsynchronously);
            int prompts = 0;
            Task host = RemoteSession.ServeClientAsync(pair.Server, code, 1, slots, _ => { }, _ => { },
                new HostOptions(false, false), _ => { }, (guest, joined) =>
                {
                    if (joined) attached.TrySetResult(guest);
                }, stop, new SharedVideoHub(), null, approvals, (_, _, _) =>
                {
                    prompts++;
                    return Task.FromResult(admit);
                });
            try
            {
                await using var input = await pair.Client.OpenOutboundStreamAsync(QuicStreamType.Bidirectional, deadline.Token);
                byte[] reply = new byte[1];
                byte[] login = [.. "SRP1"u8, .. code.Secret, 0, 5, .. "Same!"u8, .. presented];
                await input.WriteAsync(login, deadline.Token);
                await input.ReadExactlyAsync(reply, deadline.Token);
                Require(prompts == (expectPrompt ? 1 : 0), "La solicitud de aprobación no coincidió.");
                Require(reply[0] == (admit ? 1 : 3), "Respuesta de autorización inesperada.");
                byte[] next = protocol == "remote-play/9" && admit ? new byte[GuestResumption.TicketSize] : [];
                if (next.Length > 0)
                {
                    await input.ReadExactlyAsync(next, deadline.Token);
                    Require(!next.AsSpan().SequenceEqual(GuestResumption.EmptyTicket), "No se emitió un permiso temporal.");
                }
                if (admit)
                {
                    GuestSession guest = await attached.Task.WaitAsync(deadline.Token);
                    if (!expectPrompt)
                        Require(!guest.Permissions.HasFlag(GuestDevices.Pad), "Se restauró un permiso revocado al reconectar.");
                    guest.SetPermission(GuestDevices.Pad, false);
                    if (kick) await guest.KickAsync();
                    else await stop.CancelAsync();
                }
                await host.WaitAsync(deadline.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                Require(host.IsCompleted, "El anfitrión no terminó la sesión de prueba.");
                return next;
            }
            finally
            {
                await stop.CancelAsync();
                await host.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    // The guest comes back while the host still believes that the first connection is alive.
    private static async Task ReplaceDeadConnectionAsync(GuestResumption approvals, AccessCode code)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var slots = new SemaphoreSlim(1, 1); // A single place: coming back needs the old one released.
        using var firstStop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        using var secondStop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        await using var before = await Pair.CreateAsync("remote-play/9");
        await using var after = await Pair.CreateAsync("remote-play/9");
        int prompts = 0, present = 0, most = 0;
        Task Serve(Pair pair, CancellationTokenSource stop) => RemoteSession.ServeClientAsync(pair.Server, code, 1, slots, _ => { }, _ => { },
            new HostOptions(false, false), _ => { }, (_, joined) => most = Math.Max(most, joined ? Interlocked.Increment(ref present) : Interlocked.Decrement(ref present)),
            stop, new SharedVideoHub(), null, approvals, (_, _, _) => { prompts++; return Task.FromResult(true); });
        Task first = Serve(before, firstStop), second = Serve(after, secondStop);
        try
        {
            byte[] ticket = await LoginAsync(before, GuestResumption.EmptyTicket.ToArray());
            var clock = Stopwatch.StartNew();
            await LoginAsync(after, ticket);
            Require(prompts == 1, "Se pidió aprobación otra vez al volver.");
            Require(most == 1 && firstStop.IsCancellationRequested, "El invitado apareció dos veces.");
            Console.WriteLine($"Relevo de una conexión muerta en {clock.ElapsedMilliseconds} ms.");
        }
        finally
        {
            await firstStop.CancelAsync();
            await secondStop.CancelAsync();
            await Task.WhenAll(first, second).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        async Task<byte[]> LoginAsync(Pair pair, byte[] presented)
        {
            var input = await pair.Client.OpenOutboundStreamAsync(QuicStreamType.Bidirectional, deadline.Token);
            byte[] login = [.. "SRP1"u8, .. code.Secret, 0, 5, .. "Same!"u8, .. presented];
            await input.WriteAsync(login, deadline.Token);
            byte[] reply = new byte[1 + GuestResumption.TicketSize];
            await input.ReadExactlyAsync(reply, deadline.Token);
            Require(reply[0] == 1, "El anfitrión no admitió al invitado.");
            return reply[1..];
        }
    }

    private static async Task ConnectionErrorsAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        using var certificate = RemoteSession.CreateCertificate();
        using var other = RemoteSession.CreateCertificate();
        AccessCode code = AccessCode.Create(certificate);
        var incoming = new IncomingAttempts();
        var listening = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        const string binding = "Esperando cliente en ";
        string folder = Directory.CreateTempSubdirectory("rpc-errores-").FullName;
        using var hostStop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        Task host = RemoteSession.HostAsync(IPAddress.Loopback, 0, certificate, code, status =>
        {
            if (status.StartsWith(binding, StringComparison.Ordinal))
                listening.TrySetResult(IPEndPoint.Parse(status[binding.Length..]).Port);
        }, _ => { }, hostStop.Token, options: new HostOptions(false, false), incoming: incoming);
        try
        {
            int port = await listening.Task.WaitAsync(deadline.Token);
            using var silent = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            silent.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            await FailsAsync("codigo_incorrecto", port, AccessCode.Create(other));
            await FailsAsync("codigo_incorrecto", port, code with { Secret = new byte[code.Secret.Length] });
            await FailsAsync("sin_respuesta", ((IPEndPoint)silent.LocalEndPoint!).Port, code);
            Require(incoming.Current is { External: 0, Local: 2, Failed: 1 }, $"Recuento inesperado: {incoming.Current}.");
        }
        finally
        {
            await hostStop.CancelAsync();
            await host.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Directory.Delete(folder, recursive: true);
        }

        async Task FailsAsync(string expected, int port, AccessCode used)
        {
            Exception? failure = null;
            try
            {
                await RemoteSession.ConnectAsync(IPAddress.Loopback, port, used, () => { }, frame => frame.Dispose(), () => null, deadline.Token,
                    options: new ClientOptions(false, null, DiagnosticDirectory: folder));
            }
            catch (Exception ex) { failure = ex; }
            Require(failure is not null && ConnectionHealth.Category(failure) == expected, $"Se esperaba {expected} y llegó {failure}.");
            string file = Directory.GetFiles(folder, "quic-cliente-*.csv").Single();
            string[] lines = File.ReadAllLines(file);
            File.Delete(file);
            Require(lines.Length > 1 && lines.All(line => line.Split(',').Length == 18), "La estructura del CSV no es uniforme.");
            Require(lines[^1].Split(',')[14] == expected && !string.Join("", lines).Contains("127.0.0.1"), "El CSV no dice la causa: " + lines[^1]);
        }
    }

    private static async Task AutoQuicCsvAsync(string directory)
    {
        await TrialAsync("base", false, false);
        await TrialAsync("desconectada", true, false);
        await TrialAsync("interrumpida", true, true);

        async Task TrialAsync(string name, bool capture, bool cut)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var hostStop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            using var clientStop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            using var certificate = RemoteSession.CreateCertificate();
            AccessCode code = AccessCode.Create(certificate);
            var listening = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sampleReady = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            string folder = Path.Combine(directory, name);
            int frames = 0;
            var clock = new Stopwatch();
            string encoder = "";
            const string binding = "Esperando cliente en ";
            Task host = RemoteSession.HostAsync(IPAddress.Loopback, 0, certificate, code,
                status =>
                {
                    if (status.StartsWith(binding, StringComparison.Ordinal))
                        listening.TrySetResult(IPEndPoint.Parse(status[binding.Length..]).Port);
                }, _ => { }, hostStop.Token, codec => encoder = codec,
                new HostOptions(false, false, BandwidthMbps: 50, MaxFps: 120, Encoder: 1));
            Task? client = null;
            try
            {
                int port = await listening.Task.WaitAsync(deadline.Token);
                client = RemoteSession.ConnectAsync(IPAddress.Loopback, port, code, () => { }, frame =>
                {
                    using (frame)
                        Require(frame.Size == new Size(1920, 1080), "Se alteró la resolución del video.");
                    if (++frames == 240) clock.Start();
                    if (frames == 840) sampleReady.TrySetResult(600 / clock.Elapsed.TotalSeconds);
                }, () => null, clientStop.Token, options: new ClientOptions(false, null, Qualities.Encode(1, 3),
                    VideoDecoder.Nvidia, GuestName: "Invitado privado de prueba", DiagnosticDirectory: capture ? folder : null));
                double fps = await sampleReady.Task.WaitAsync(deadline.Token);
                Require(encoder.Contains("NVIDIA NVENC", StringComparison.Ordinal), "El anfitrión cambió de codificador.");
                if (cut) await hostStop.CancelAsync();
                else await clientStop.CancelAsync();
                await client.WaitAsync(deadline.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (capture)
                {
                    string[] files = Directory.GetFiles(folder, "quic-cliente-*.csv");
                    Require(files.Length == 1, "El intento no creó exactamente un informe.");
                    string[] lines = File.ReadAllLines(files[0]);
                    Require(lines.Length > 1 && lines.Skip(1).All(line => line.Split(',').Length == 18),
                        "La estructura del CSV no es uniforme.");
                    Require(lines.Skip(1).Any(line =>
                    {
                        string[] columns = line.Split(',');
                        return columns[2] == name && columns[4] == "disponible" && columns[6] != "";
                    }), "El CSV no registró el resultado, ETW y el RTT de la sesión.");
                    Require(lines.Skip(1).Any(line => line.Split(',')[10] != ""), "No aparecen los contadores nativos de paquetes.");
                    string report = string.Join('\n', lines);
                    Require(!report.Contains("127.0.0.1") && !report.Contains("Invitado privado") && !report.Contains(code.ToString()),
                        "El diagnóstico conserva datos privados.");
                }
                Console.WriteLine(FormattableString.Invariant($"PASS {name}: 1080p, perfil 120 FPS/50 Mbps, {fps:0.0} FPS decodificados, {encoder}"));
            }
            finally
            {
                await clientStop.CancelAsync();
                await hostStop.CancelAsync();
                await Task.WhenAll(host, client ?? Task.CompletedTask).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private static async Task CadenceAsync(int seconds, string? filter)
    {
        if (filter is "gfx240" or "gfx180" or "gfxnative")
        {
            MethodInfo graphics = typeof(VideoFeed).GetMethod("GraphicsCapture", BindingFlags.NonPublic | BindingFlags.Static)!;
            string original = (string)graphics.Invoke(null, [VideoFeed.ScreenList()[0].Bounds, new Size(1920, 1080), 120])!;
            filter = filter switch
            {
                "gfx240" => original.Replace("max_framerate=120:", "max_framerate=240:", StringComparison.Ordinal),
                "gfx180" => original.Replace("max_framerate=120:", "max_framerate=180:", StringComparison.Ordinal),
                _ => original.Replace(",fps=120", ":dup_frames=1", StringComparison.Ordinal)
            };
        }
        CadenceMetrics.CaptureFilter = filter;
        await using var pair = await Pair.CreateAsync("remote-play/6");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 15));
        MethodInfo sendVideo = typeof(RemoteSession).GetMethod("SendVideoAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        MethodInfo receiveVideo = typeof(RemoteSession).GetMethod("ReceiveVideoAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var quality = new VideoQuality("1080p", 1920, 1080, 120, 50);
        var options = new HostOptions(false, false, BandwidthMbps: 50, MaxFps: 120, Encoder: 1);
        string encoder = "";
        Task host = (Task)sendVideo.Invoke(null, [pair.Server, true, true, (Action<string>)(value => encoder = value), quality,
            options, true, new SharedVideoHub(), null, new GuestSession("Prueba", "", GuestDevices.None, false, true, stop), 1, stop.Token])!;
        Task client = (Task)receiveVideo.Invoke(null, [pair.Client, true, false, VideoDecoder.Nvidia, true,
            (Action)(() => { }), (Action<VideoFrame>)(frame =>
            {
                try { Require(frame.Size == new Size(1920, 1080), "El capturador no entregó 1080p."); }
                finally { frame.Dispose(); }
                CadenceMetrics.Decoded();
            }),
            (Action<string>)(_ => { }), new FeatureStatus(_ => { }), new List<Task>(), stop.Token, null])!;
        try
        {
            Task duration = Task.Delay(TimeSpan.FromSeconds(seconds), stop.Token);
            Task finished = await Task.WhenAny(duration, host, client);
            await finished;
            if (finished != duration) throw new IOException("Terminó el video de la prueba.");
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(host, client).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        Require(encoder.Contains("NVIDIA NVENC", StringComparison.Ordinal), "El capturador no usó NVENC.");
        if (Environment.GetEnvironmentVariable("REMOTEPLAY_TIMING_CSV") is { Length: > 0 } timingPath)
            EncoderTiming.Write(timingPath);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { Event = "CADENCE", Filter = filter ?? "current", Seconds = seconds, Encoder = encoder, Metrics = CadenceMetrics.Summary() }));
    }

    private static async Task PowerLifecycleAsync()
    {
        int before = SessionPower.ActiveCount;
        using var first = SessionPower.Acquire("prueba de anfitrión");
        SafeFileHandle? firstHandle = first.RequestHandle;
        Require(firstHandle is not null && GetHandleInformation(firstHandle, out _), "No se creó una solicitud real de energía en Windows.");
        using var second = SessionPower.Acquire("prueba de cliente");
        Require(SessionPower.ActiveCount == before + 2, "No se contabilizaron las dos sesiones.");
        await Task.Run(first.Dispose);
        Require(firstHandle!.IsClosed, "No se cerró el handle de la primera sesión.");
        Require(SessionPower.ActiveCount == before + 1 && second.RequestHandle is { IsClosed: false } secondHandle &&
            GetHandleInformation(secondHandle, out _), "Cerrar una sesión liberó la protección de la otra.");
        await Task.Run(second.Dispose);
        second.Dispose();
        Require(SessionPower.ActiveCount == before, "Quedó una protección activa después de desconectar.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetHandleInformation(SafeFileHandle handle, out uint flags);

    private static Task CopyAsync(Stream source, Stream target, CancellationToken stop) =>
        (Task)Pump.Invoke(null, [source, target, stop])!;

    private static async Task ResetDuringDecoderStallAsync()
    {
        await using var pair = await Pair.CreateAsync();
        using var stop = new CancellationTokenSource();
        await using var sending = await pair.Server.OpenOutboundStreamAsync(QuicStreamType.Unidirectional);
        await sending.WriteAsync(new byte[1024]);
        await using var receiving = await pair.Client.AcceptInboundStreamAsync();
        using var blocked = new BlockedDecoder();
        Task read = VideoStreamLifetime.ReceiveAsync(receiving.ReadsClosed, token => CopyAsync(receiving, blocked, token), stop.Token);
        try
        {
            await blocked.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            sending.Abort(QuicAbortDirection.Write, Replacement);
            try
            {
                await read.WaitAsync(TimeSpan.FromSeconds(2));
                throw new InvalidOperationException("No se propagó el reemplazo del canal.");
            }
            catch (QuicException ex) when (ex.QuicError == QuicError.StreamAborted && ex.ApplicationErrorCode == Replacement) { }
            Require(blocked.Pending == 0, "El bombeo al decoder sigue pendiente.");
            // The same connection must remain usable after replacing the video stream.
            await TransferAsync(pair);
        }
        finally
        {
            await stop.CancelAsync();
            await read.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static async Task HostRecoveryAsync(bool interruptCapture)
    {
        // Actual screen capture is sent only to loopback and discarded, never saved.
        await using var pair = await Pair.CreateAsync("remote-play/6");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        MethodInfo sendVideo = typeof(RemoteSession).GetMethod("SendVideoAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var quality = new VideoQuality("1080p", 1920, 1080, 120, 50);
        var options = new HostOptions(false, false, BandwidthMbps: 50, MaxFps: 120, Encoder: 1);
        Task host = (Task)sendVideo.Invoke(null, [pair.Server, true, true, (Action<string>)(_ => { }), quality,
            options, true, new SharedVideoHub(), null, new GuestSession("Prueba", "", GuestDevices.None, false, true, stop), 1, stop.Token])!;
        Task? read = null;
        try
        {
            await using var receiving = await pair.Client.AcceptInboundStreamAsync(stop.Token);
            using var blocked = new BlockedDecoder();
            if (interruptCapture)
            {
                var activeVideo = new byte[5];
                await receiving.ReadExactlyAsync(activeVideo, stop.Token);
                Require(activeVideo[0] == VideoFeed.SharedH264, "No inició la captura compartida.");
                read = VideoStreamLifetime.ReceiveAsync(receiving.ReadsClosed,
                    token => receiving.CopyToAsync(Stream.Null, token), stop.Token);
                const string marker = "PID FFmpeg=";
                string started = ConnectionLog.Lines.First(line => line.Contains("Anfitrión · FFmpeg iniciado"));
                int begin = started.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
                using Process encoder = Process.GetProcessById(int.Parse(started.AsSpan(begin, started.IndexOf(';', begin) - begin)));
                Require(encoder.ProcessName.Equals("ffmpeg", StringComparison.OrdinalIgnoreCase), "El proceso de prueba no es FFmpeg.");
                encoder.Kill();
            }
            else
            {
                read = VideoStreamLifetime.ReceiveAsync(receiving.ReadsClosed, token => CopyAsync(receiving, blocked, token), stop.Token);
                await blocked.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
            }
            try { await read.WaitAsync(TimeSpan.FromSeconds(12)); throw new InvalidOperationException("No se reinició el canal."); }
            catch (QuicException ex) when (ex.QuicError == QuicError.StreamAborted && ex.ApplicationErrorCode == Replacement) { }
            Require(blocked.Pending == 0, "El decoder anterior no se liberó.");
            await receiving.DisposeAsync();
            Task<QuicStream> acceptingNext = pair.Client.AcceptInboundStreamAsync(stop.Token).AsTask();
            if (await Task.WhenAny(acceptingNext, host) == host) await host;
            await using var next = await acceptingNext;
            var header = new byte[5];
            await next.ReadExactlyAsync(header, stop.Token);
            Require(header[0] == VideoFeed.SharedH264 &&
                BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(1)) == 1920 &&
                BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(3)) == 1080, "Se cambió el formato o la resolución al recuperar.");
            Require(await next.ReadAsync(new byte[4096], stop.Token) > 0, "No volvió el video.");
            Require(!host.IsCompleted, "Se cerró la sesión del anfitrión.");
            Require(ConnectionLog.Lines.Any(line => line.Contains("reemplazando solo el canal de video") &&
                line.Contains(interruptCapture ? "captura FFmpeg interrumpida" : "envío QUIC bloqueado") &&
                line.Contains("120 FPS") && line.Contains("50 Mbps")), "No se conservó el perfil de video.");
        }
        finally
        {
            await stop.CancelAsync();
            if (read is not null) await read.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await host.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static async Task SoakAsync(int minutes, bool injectStalls)
    {
        if (minutes is < 1 or > 30) throw new ArgumentOutOfRangeException(nameof(minutes));
        ConnectionLog.Sink = text => Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            { Event = "DIAGNOSTIC", At = DateTimeOffset.Now, Text = text }));
        await using var pair = await Pair.CreateAsync("remote-play/9");
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(minutes).Add(TimeSpan.FromSeconds(30)));
        MethodInfo sendVideo = typeof(RemoteSession).GetMethod("SendVideoAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var quality = new VideoQuality("1080p", 1920, 1080, 120, 50);
        var options = new HostOptions(false, false, BandwidthMbps: 50, MaxFps: 120, Encoder: 1);
        long frames = 0, lastFrame = 0;
        int resets = 0, freeze = 0, deliberate = 0;
        double rtt = 0;
        long started = Stopwatch.GetTimestamp();
        Task host = (Task)sendVideo.Invoke(null, [pair.Server, true, true, (Action<string>)(_ => { }), quality,
            options, true, new SharedVideoHub(), null, new GuestSession("Prueba", "", GuestDevices.None, false, true, stop), 1, stop.Token])!;
        Task client = injectStalls ? ReceiveAsync() : ReceiveActualAsync();
        Task control = ControlAsync();
        long previousFrames = 0;
        double previousSeconds = 0;
        try
        {
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { Event = "START", Minutes = minutes, Width = 1920, Height = 1080, Fps = 120, Mbps = 50, Decoder = "Nvidia", LoopbackOnly = true, InjectStalls = injectStalls, AwakeRequests = SessionPower.ActiveCount }));
            while (Stopwatch.GetElapsedTime(started).TotalMinutes < minutes)
            {
                TimeSpan left = TimeSpan.FromMinutes(minutes) - Stopwatch.GetElapsedTime(started);
                Task tick = Task.Delay(left < TimeSpan.FromSeconds(45) ? left : TimeSpan.FromSeconds(45), stop.Token);
                Task finished = await Task.WhenAny(tick, host, client, control);
                if (finished != tick)
                {
                    await finished;
                    throw new IOException("Un canal de la prueba terminó antes del plazo.");
                }
                await tick;
                double seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
                long count = Interlocked.Read(ref frames);
                long stamp = Interlocked.Read(ref lastFrame);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    Event = "PROGRESS", Seconds = Math.Round(seconds, 1), Frames = count,
                    FpsLastWindow = Math.Round((count - previousFrames) / (seconds - previousSeconds), 2),
                    VideoResets = Volatile.Read(ref resets), DeliberateFreezes = deliberate,
                    ControlRttMs = Math.Round(Volatile.Read(ref rtt), 2),
                    LastFrameAgeMs = stamp == 0 ? -1 : (int)Stopwatch.GetElapsedTime(stamp).TotalMilliseconds,
                    Warnings = ConnectionLog.Lines.Count(line => line.Contains("sin avanzar")),
                    AwakeRequests = SessionPower.ActiveCount
                }));
                previousFrames = count; previousSeconds = seconds;
                // Exercise recovery before and after the old ~20-minute failure interval.
                if (injectStalls && ((deliberate == 0 && seconds >= 90) || (deliberate == 1 && seconds >= 23 * 60)))
                {
                    Interlocked.Exchange(ref freeze, 1);
                    deliberate++;
                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { Event = "INJECT_DECODER_STALL", Seconds = Math.Round(seconds, 1), Number = deliberate }));
                }
            }
            if (Volatile.Read(ref resets) != deliberate) throw new IOException("No se recuperaron todos los bloqueos controlados.");
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(host, client, control).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            ConnectionLog.Sink = null;
        }
        Require(SessionPower.ActiveCount == 0, "La protección de energía no se liberó al cerrar.");
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            Event = "PASS", Seconds = Math.Round(Stopwatch.GetElapsedTime(started).TotalSeconds, 1),
            Frames = Interlocked.Read(ref frames), VideoResets = resets, DeliberateFreezes = deliberate,
            AwakeRequestsAfterClose = SessionPower.ActiveCount, CleanupCompleted = true,
            Diagnostics = ConnectionLog.Lines.ToArray()
        }));

        Task ReceiveActualAsync()
        {
            MethodInfo method = typeof(RemoteSession).GetMethod("ReceiveVideoAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            return (Task)method.Invoke(null, [pair.Client, true, false, VideoDecoder.Nvidia, true,
                (Action)(() => { }), (Action<VideoFrame>)(frame =>
                {
                    Require(frame.Width == 1920 && frame.Height == 1080, "Cambió la resolución.");
                    frame.Dispose();
                    Interlocked.Increment(ref frames);
                    Interlocked.Exchange(ref lastFrame, Stopwatch.GetTimestamp());
                }), (Action<string>)(_ => { }), new FeatureStatus(_ => { }), new List<Task>(), stop.Token, null])!;
        }

        async Task ReceiveAsync()
        {
            using var awake = SessionPower.Acquire("cliente de prueba");
            while (!stop.IsCancellationRequested)
            {
                await using var video = await pair.Client.AcceptInboundStreamAsync(stop.Token);
                try
                {
                    await VideoStreamLifetime.ReceiveAsync(video.ReadsClosed, token =>
                        VideoFeed.ReceiveAsync(video, true, _ => { }, frame =>
                        {
                            if (Interlocked.Exchange(ref freeze, 0) != 0)
                            {
                                // Simulate a consumer that stopped draining FFmpeg. Cancellation
                                // of this segment must release it when the host replaces video.
                                try { token.WaitHandle.WaitOne(); token.ThrowIfCancellationRequested(); }
                                finally { frame.Dispose(); }
                            }
                            else
                            {
                                Require(frame.Width == 1920 && frame.Height == 1080, "Cambió la resolución.");
                                frame.Dispose();
                                Interlocked.Increment(ref frames);
                                Interlocked.Exchange(ref lastFrame, Stopwatch.GetTimestamp());
                            }
                        }, token, decoder: VideoDecoder.Nvidia, highFrameRate: true, lowLatency: true, shared: true), stop.Token);
                    throw new EndOfStreamException("Terminó el video de la prueba.");
                }
                catch (QuicException ex) when (ex.QuicError == QuicError.StreamAborted && ex.ApplicationErrorCode == Replacement &&
                    !stop.IsCancellationRequested)
                {
                    Interlocked.Increment(ref resets);
                    ConnectionLog.Note("SOAK: mismo QUIC, canal de video reemplazado correctamente.");
                }
            }
        }

        async Task ControlAsync()
        {
            Task<QuicStream> accepting = pair.Server.AcceptInboundStreamAsync(stop.Token).AsTask();
            await using var input = await pair.Client.OpenOutboundStreamAsync(QuicStreamType.Bidirectional, stop.Token);
            await input.WriteAsync(new byte[] { 1 }, stop.Token);
            await using var echo = await accepting;
            var marker = new byte[1];
            await echo.ReadExactlyAsync(marker, stop.Token);
            Task answering = Task.Run(async () =>
            {
                var buffer = new byte[8];
                while (!stop.IsCancellationRequested)
                {
                    await echo.ReadExactlyAsync(buffer, stop.Token);
                    await echo.WriteAsync(buffer, stop.Token);
                }
            });
            try
            {
                var packet = new byte[8];
                while (!stop.IsCancellationRequested)
                {
                    long stamp = Stopwatch.GetTimestamp();
                    BinaryPrimitives.WriteInt64LittleEndian(packet, stamp);
                    await input.WriteAsync(packet, stop.Token);
                    await input.ReadExactlyAsync(packet, stop.Token);
                    Interlocked.Exchange(ref rtt, Stopwatch.GetElapsedTime(BinaryPrimitives.ReadInt64LittleEndian(packet)).TotalMilliseconds);
                    await Task.Delay(200, stop.Token);
                }
            }
            finally { await answering.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing); }
        }
    }

    private static async Task HealthyTransferAsync()
    {
        await using var pair = await Pair.CreateAsync();
        await TransferAsync(pair);
    }

    private static async Task TransferAsync(Pair pair)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        byte[] bytes = RandomNumberGenerator.GetBytes(512 * 1024);
        await using var sending = await pair.Server.OpenOutboundStreamAsync(QuicStreamType.Unidirectional, stop.Token);
        Task write = Task.Run(async () =>
        {
            await sending.WriteAsync(bytes, stop.Token);
            sending.CompleteWrites();
        });
        await using var receiving = await pair.Client.AcceptInboundStreamAsync(stop.Token);
        using var decodedInput = new MemoryStream();
        await VideoStreamLifetime.ReceiveAsync(receiving.ReadsClosed,
            token => CopyAsync(receiving, decodedInput, token), stop.Token);
        await write;
        Require(decodedInput.ToArray().AsSpan().SequenceEqual(bytes), "Se alteraron o perdieron bytes de video.");
    }

    private static async Task CancelAsync()
    {
        await using var pair = await Pair.CreateAsync();
        using var stop = new CancellationTokenSource();
        await using var sending = await pair.Server.OpenOutboundStreamAsync(QuicStreamType.Unidirectional);
        await sending.WriteAsync(new byte[1024]);
        await using var receiving = await pair.Client.AcceptInboundStreamAsync();
        using var blocked = new BlockedDecoder();
        Task read = VideoStreamLifetime.ReceiveAsync(receiving.ReadsClosed, token => CopyAsync(receiving, blocked, token), stop.Token);
        await blocked.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await stop.CancelAsync();
        try { await read.WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Require(blocked.Pending == 0, "La cancelación dejó una escritura pendiente.");
    }

    private static async Task DiagnoseDecoderAsync()
    {
        await using var pair = await Pair.CreateAsync();
        using var stop = new CancellationTokenSource();
        await using var sending = await pair.Server.OpenOutboundStreamAsync(QuicStreamType.Unidirectional);
        await sending.WriteAsync(new byte[1024]);
        await using var receiving = await pair.Client.AcceptInboundStreamAsync();
        using var blocked = new BlockedDecoder();
        Task read = VideoStreamLifetime.ReceiveAsync(receiving.ReadsClosed, token => CopyAsync(receiving, blocked, token), stop.Token);
        try
        {
            await UntilAsync(() => ConnectionLog.Lines.Any(line => line.Contains("Cliente · entrada FFmpeg") && line.Contains("sin avanzar")));
            Require(!ConnectionLog.Lines.Any(line => line.Contains("Cliente · recepción QUIC") && line.Contains("sin avanzar")),
                "Se atribuyó el bloqueo del decoder a la recepción.");
        }
        finally
        {
            await stop.CancelAsync();
            await read.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static async Task PauseNetworkAsync()
    {
        await using var pair = await Pair.CreateAsync();
        using var stop = new CancellationTokenSource();
        byte[] before = RandomNumberGenerator.GetBytes(2048), after = RandomNumberGenerator.GetBytes(2048);
        await using var sending = await pair.Server.OpenOutboundStreamAsync(QuicStreamType.Unidirectional);
        await sending.WriteAsync(before);
        await using var receiving = await pair.Client.AcceptInboundStreamAsync();
        using var decoded = new MemoryStream();
        Task read = VideoStreamLifetime.ReceiveAsync(receiving.ReadsClosed, token => CopyAsync(receiving, decoded, token), stop.Token);
        try
        {
            await UntilAsync(() => ConnectionLog.Lines.Any(line => line.Contains("Cliente · recepción QUIC") && line.Contains("sin avanzar")));
            Require(!ConnectionLog.Lines.Any(line => line.Contains("Cliente · entrada FFmpeg") && line.Contains("sin avanzar")),
                "Se atribuyó la ausencia de datos a FFmpeg.");
            await sending.WriteAsync(after);
            sending.CompleteWrites();
            await read.WaitAsync(TimeSpan.FromSeconds(3));
            Require(decoded.ToArray().AsSpan().SequenceEqual([.. before, .. after]), "Se perdieron datos al reanudar.");
        }
        finally
        {
            await stop.CancelAsync();
            await read.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static Task RecoveryBudgetAsync()
    {
        var budget = new VideoRecoveryBudget();
        for (int i = 0; i < 3; i++) Require(budget.TryRecover(TimeSpan.FromSeconds(8)), "Se agotó antes del límite.");
        Require(!budget.TryRecover(TimeSpan.FromSeconds(8)), "No se limitó la repetición de reinicios.");
        Require(budget.TryRecover(TimeSpan.FromMinutes(2)) && budget.Attempts == 1, "No se recuperó el presupuesto tras una sesión estable.");
        Require(budget.TryRecover(TimeSpan.FromSeconds(8), sendStalled: true), "No se intentó reemplazar el primer canal bloqueado.");
        Require(!budget.TryRecover(TimeSpan.FromSeconds(8), sendStalled: true), "Se abrió un tercer canal sobre la conexión QUIC bloqueada.");
        Require(budget.TryRecover(TimeSpan.FromMinutes(2), sendStalled: true), "No se restauró la recuperación tras un canal estable.");
        return Task.CompletedTask;
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        while (!condition()) await Task.Delay(20, deadline.Token);
    }

    private static async Task DecodeClipAsync(string path, int width, int height, int fps, VideoDecoder decoder)
    {
        byte[] flv = await File.ReadAllBytesAsync(path);
        var tags = new List<(int Offset, int Length, bool Frame)>();
        for (int offset = 13; offset < flv.Length;)
        {
            int length = 11 + (flv[offset + 1] << 16 | flv[offset + 2] << 8 | flv[offset + 3]) + 4;
            tags.Add((offset, length, flv[offset] == 9 && flv[offset + 12] == 1));
            offset += length;
        }
        int expected = tags.Count(tag => tag.Frame);
        var sentAt = new long[expected];
        var latencies = new double[expected];
        var allFrames = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var pair = await Pair.CreateAsync();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        await using var sending = await pair.Server.OpenOutboundStreamAsync(QuicStreamType.Unidirectional, stop.Token);
        var header = new byte[5];
        header[0] = VideoFeed.SharedH264;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(1), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(3), (ushort)height);
        await sending.WriteAsync(header, stop.Token);
        await using var receiving = await pair.Client.AcceptInboundStreamAsync(stop.Token);
        int decoded = 0;
        long first = 0, last = 0, warmupEnd = 0;
        Task read = VideoStreamLifetime.ReceiveAsync(receiving.ReadsClosed, token =>
            VideoFeed.ReceiveAsync(receiving, true, _ => { }, frame =>
            {
                Require(frame.Width == width && frame.Height == height, "Cambió la resolución decodificada.");
                frame.Dispose();
                long now = Stopwatch.GetTimestamp();
                int count = Interlocked.Increment(ref decoded);
                if (count == 1) first = now;
                if (count == fps) warmupEnd = now;
                Interlocked.Exchange(ref last, now);
                if (count <= expected)
                    latencies[count - 1] = Stopwatch.GetElapsedTime(Interlocked.Read(ref sentAt[count - 1]), now).TotalMilliseconds;
                if (count == expected) allFrames.TrySetResult();
            }, token, decoder: decoder, highFrameRate: true, lowLatency: true, shared: true), stop.Token);
        try
        {
            await sending.WriteAsync(flv.AsMemory(0, 13), stop.Token);
            int frameIndex = 0;
            long started = Stopwatch.GetTimestamp();
            foreach (var tag in tags)
            {
                if (tag.Frame)
                {
                    TimeSpan remaining = TimeSpan.FromSeconds(frameIndex++ / (double)fps) - Stopwatch.GetElapsedTime(started);
                    if (remaining > TimeSpan.Zero) await Task.Delay(remaining, stop.Token);
                    Interlocked.Exchange(ref sentAt[frameIndex - 1], Stopwatch.GetTimestamp());
                }
                await sending.WriteAsync(flv.AsMemory(tag.Offset, tag.Length), stop.Token);
                if (read.IsCompleted) await read;
            }
            while (Volatile.Read(ref decoded) < expected)
            {
                if (read.IsCompleted) await read;
                await Task.Delay(10, stop.Token);
            }
            await allFrames.Task.WaitAsync(stop.Token);
            double deliveredFps = (decoded - 1) / Stopwatch.GetElapsedTime(first, last).TotalSeconds;
            double[] stableLatency = latencies.Skip(fps).Order().ToArray();
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            {
                Width = width, Height = height, TargetFps = fps, Decoder = decoder.ToString(),
                Frames = decoded, Expected = expected, ActiveDecodeFps = Math.Round(deliveredFps, 2),
                SteadyFps = Math.Round((decoded - fps) / Stopwatch.GetElapsedTime(warmupEnd, last).TotalSeconds, 2),
                SendToDecodedMeanMs = Math.Round(stableLatency.Average(), 2),
                SendToDecodedP95Ms = Math.Round(stableLatency[(int)(stableLatency.Length * .95)], 2),
                EncodedSHA256 = Convert.ToHexStringLower(SHA256.HashData(flv)),
                Warnings = ConnectionLog.Lines.Count(line => line.Contains("sin avanzar"))
            }));
        }
        finally
        {
            await stop.CancelAsync();
            await read.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class BlockedDecoder : MemoryStream
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Pending;
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Pending);
            Started.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            finally { Interlocked.Decrement(ref Pending); }
        }
    }

    private sealed class Pair(QuicListener listener, QuicConnection client, QuicConnection server, X509Certificate2 cert) : IAsyncDisposable
    {
        internal QuicConnection Client => client;
        internal QuicConnection Server => server;

        internal static async Task<Pair> CreateAsync(string applicationProtocol = "remote-play-local-test", long streamErrorCode = 0)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var protocol = new SslApplicationProtocol(applicationProtocol);
            X509Certificate2 cert = RemoteSession.CreateCertificate();
            byte[] expected = cert.GetCertHash(HashAlgorithmName.SHA256);
            QuicListener listener = await QuicListener.ListenAsync(new QuicListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ApplicationProtocols = [protocol],
                ConnectionOptionsCallback = (_, _, _) => ValueTask.FromResult(new QuicServerConnectionOptions
                {
                    DefaultCloseErrorCode = 0, DefaultStreamErrorCode = streamErrorCode,
                    MaxInboundBidirectionalStreams = 1,
                    ServerAuthenticationOptions = new SslServerAuthenticationOptions
                    {
                        ApplicationProtocols = [protocol], ServerCertificate = cert,
                        EnabledSslProtocols = SslProtocols.Tls13
                    }
                })
            }, timeout.Token);
            Task<QuicConnection> accepting = listener.AcceptConnectionAsync(timeout.Token).AsTask();
            QuicConnection client = await QuicConnection.ConnectAsync(new QuicClientConnectionOptions
            {
                RemoteEndPoint = listener.LocalEndPoint, DefaultCloseErrorCode = 0, DefaultStreamErrorCode = streamErrorCode,
                MaxInboundUnidirectionalStreams = 2,
                ClientAuthenticationOptions = new SslClientAuthenticationOptions
                {
                    TargetHost = "RemotePlay", ApplicationProtocols = [protocol], EnabledSslProtocols = SslProtocols.Tls13,
                    RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate is not null &&
                        CryptographicOperations.FixedTimeEquals(certificate.GetCertHash(HashAlgorithmName.SHA256), expected)
                }
            }, timeout.Token);
            return new Pair(listener, client, await accepting, cert);
        }

        public async ValueTask DisposeAsync()
        {
            await client.DisposeAsync();
            await server.DisposeAsync();
            await listener.DisposeAsync();
            cert.Dispose();
        }
    }
}

internal static class ConnectionLog
{
    internal static ConcurrentQueue<string> Lines { get; } = new();
    internal static Action<string>? Sink { get; set; }
    internal static string FilePath => Path.Combine(AppContext.BaseDirectory, "Datos", "conexion.log");
    internal static void Note(string text) { Lines.Enqueue(text); Sink?.Invoke(text); }
    internal static void Write(string role, string stage, Exception error) => Note($"{role} {stage}: {error}");
}
