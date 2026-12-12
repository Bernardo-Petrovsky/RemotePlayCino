using System.Collections.Concurrent;
using RemotePlay;

var failures = new List<string>();
await RunAsync("Detecta captura detenida sin culpar al envío", CaptureStallAsync);
await RunAsync("Una captura sin datos se interrumpe para poder reiniciarla", CaptureWatchdogAsync);
await RunAsync("Detecta envío bloqueado mientras la captura avanza", SendStallAsync);
await RunAsync("La captura se recupera en la misma sesión", RecoveryAsync);
await RunAsync("El flujo normal no produce avisos y se cancela sin tareas pendientes", NormalAsync);
await RunAsync("Esperar a la captura no consume el plazo de escritura QUIC", IdleCaptureAsync);
await RunAsync("El diagnóstico exporta solo métricas y limita el historial", ExportPrivacyAsync);
Environment.ExitCode = failures.Count == 0 ? 0 : 1;

async Task RunAsync(string name, Func<Task> test)
{
    ConnectionLog.Lines.Clear();
    try { await test(); Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failures.Add(name); Console.WriteLine("FAIL " + name + ": " + ex.Message); }
}

static async Task CaptureStallAsync()
{
    using var stop = new CancellationTokenSource();
    var source = new FlvSource(blocked: true);
    using var target = new MemoryStream();
    Task session = StartAsync(source, target, stop.Token);
    try
    {
        await EventuallyAsync(() => Has("captura", "sin avanzar"));
        Require(!Has("envío", "sin avanzar"), "La red fue señalada pese a aceptar todas las escrituras.");
    }
    finally { await EndAsync(session, stop); }
    Require(source.PendingReads == 0, "Quedó una lectura pendiente tras cerrar.");
}

static async Task CaptureWatchdogAsync()
{
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    var source = new FlvSource(blocked: true);
    using var target = new MemoryStream();
    var hub = new SharedVideoHub();
    var profile = new SharedVideoHub.Profile(new Size(1920, 1080), 120, 50, 0, 1);
    try
    {
        await hub.TrySendAsync(profile, target, _ => { },
            (feed, token) => feed.ReadAsync(source, source.Prefix, "H.264 · prueba", token, source.StopOutput),
            stop.Token);
        throw new InvalidOperationException("No se señaló el fallo de captura.");
    }
    catch (VideoCaptureInterruptedException ex)
    {
        Require(ex.InnerException is EndOfStreamException, "No se conservó la causa del final del codificador.");
    }
    Require(Has("captura FFmpeg", "reiniciando captura"), "El límite de captura no inició la recuperación.");
    Require(!Has("envío QUIC", "sin avanzar") && source.PendingReads == 0,
        "Se confundió la captura con QUIC o quedó una lectura pendiente.");
}

static async Task SendStallAsync()
{
    using var stop = new CancellationTokenSource();
    var source = new FlvSource(blocked: false);
    using var target = new BlockedWriteStream();
    Task session = StartAsync(source, target, stop.Token);
    try
    {
        await EventuallyAsync(() => Has("envío", "sin avanzar"));
        Require(!Has("captura", "sin avanzar"), "Se culpó a FFmpeg mientras seguía produciendo video.");
        int atWarning = source.Frames;
        await EventuallyAsync(() => source.Frames > atWarning);
    }
    finally { await EndAsync(session, stop); }
    Require(source.PendingReads == 0 && target.PendingWrites == 0, "Quedaron operaciones pendientes tras cerrar.");
}

static async Task RecoveryAsync()
{
    using var stop = new CancellationTokenSource();
    var source = new FlvSource(blocked: true);
    using var target = new MemoryStream();
    Task session = StartAsync(source, target, stop.Token);
    try
    {
        await EventuallyAsync(() => Has("captura", "sin avanzar"));
        long before = target.Length;
        source.Resume();
        await EventuallyAsync(() => Has("captura", "volvió a avanzar"));
        Require(target.Length > before, "La sesión dejó de enviar video después de la pausa.");
        Require(!session.IsCompleted, "El monitor cerró una sesión que podía recuperarse.");
    }
    finally { await EndAsync(session, stop); }
}

static async Task NormalAsync()
{
    using var stop = new CancellationTokenSource();
    var source = new FlvSource(blocked: false);
    using var target = new MemoryStream();
    Task session = StartAsync(source, target, stop.Token);
    await Task.Delay(700);
    await EndAsync(session, stop);
    byte[] sent = target.ToArray();
    Require(sent.Length > 100 && source.Frames > 5, "No llegó video en la ruta normal.");
    Require(sent.AsSpan(0, 5).SequenceEqual(new byte[] { 2, 0x80, 0x07, 0x38, 0x04 }), "Se modificó el encabezado de resolución.");
    Require(sent.AsSpan(5, source.Prefix.Length).SequenceEqual(source.Prefix), "Se modificaron los bytes iniciales de video.");
    ReadOnlySpan<byte> frame = source.Prefix.AsSpan()[^20..];
    for (int offset = 5 + source.Prefix.Length; offset < sent.Length; offset += frame.Length)
        Require(sent.AsSpan(offset, frame.Length).SequenceEqual(frame), "Se modificó o truncó un paquete de video.");
    Require(!Has("sin avanzar"), "El monitor marcó como detenido un flujo activo.");
    Require(source.PendingReads == 0, "La cancelación no interrumpió la captura.");
    int linesAfterClose = ConnectionLog.Lines.Count;
    await Task.Delay(600);
    Require(ConnectionLog.Lines.Count == linesAfterClose, "El monitor siguió activo después de cerrar.");
}

static async Task IdleCaptureAsync()
{
    using var stop = new CancellationTokenSource();
    var source = new FlvSource(blocked: true);
    using var target = new MemoryStream();
    var hub = new SharedVideoHub();
    var profile = new SharedVideoHub.Profile(new Size(1920, 1080), 120, 50, 0, 1);
    Task session = hub.TrySendAsync(profile, target, _ => { },
        (feed, token) => feed.ReadAsync(source, source.Prefix, "H.264 · prueba", token),
        stop.Token, TimeSpan.FromMilliseconds(150));
    try
    {
        await Task.Delay(400);
        long before = target.Length;
        Require(before > 0, "No empezó el envío de control.");
        source.Resume();
        await EventuallyAsync(() => Has("salida de FFmpeg antes de QUIC", "PTS anterior=", "paquete=", "120 FPS"));
        Require(!Has("envío QUIC", "sin avanzar"), "La pausa del capturador se atribuyó a la red.");
        if (session.IsCompleted) await session;
        Require(target.Length > before, "Se cerró la sesión mientras esperaba a la captura.");
    }
    finally { await EndAsync(session, stop); }
}

static Task ExportPrivacyAsync()
{
    const string privateLog = "Invitado PruebaPrivada 192.168.1.88 Código=Secreto C:\\Usuarios\\Personal";
    ConnectionLog.Note(privateLog);
    _ = PerformanceMetrics.Read(1000, null, null, null);
    var history = new DiagnosticHistory();
    for (int i = 0; i <= DiagnosticHistory.Capacity; i++)
    {
        PerformanceMetrics.RecordEncoded(TimeSpan.FromMilliseconds(17));
        PerformanceMetrics.RecordDecoded();
        PerformanceMetrics.RecordDisplayed();
        PerformanceMetrics.ViewerDrop();
        PerformanceMetrics.RecordStall(PerformanceMetrics.Stall.DecoderInput);
        history.Add(PerformanceMetrics.Read(1000, i == DiagnosticHistory.Capacity ? double.NaN : i, 1920, 1080));
    }
    string json = history.Export(new Version(0, 12, 5));
    Require(!json.Contains("PruebaPrivada") && !json.Contains("192.168.1.88") &&
        !json.Contains("Secreto") && !json.Contains("Personal"), "El informe incluyó texto privado.");
    using var document = System.Text.Json.JsonDocument.Parse(json);
    var samples = document.RootElement.GetProperty("Samples");
    Require(samples.GetArrayLength() == DiagnosticHistory.Capacity && samples[0].GetProperty("RttMs").GetDouble() == 1,
        "El historial no conserva las muestras más recientes.");
    Require(samples[0].GetProperty("ViewerDrops").GetInt64() == 1 &&
        samples[0].GetProperty("DecoderInputStalls").GetInt64() == 1 &&
        samples[0].GetProperty("PeakEncoderOutputGapMs").GetDouble() == 17,
        "El informe perdió datos de rendimiento.");
    Require(samples[DiagnosticHistory.Capacity - 1].GetProperty("RttMs").ValueKind == System.Text.Json.JsonValueKind.Null,
        "La ausencia de RTT no se representa correctamente.");
    return Task.CompletedTask;
}

static Task StartAsync(FlvSource source, Stream target, CancellationToken stop)
{
    var hub = new SharedVideoHub();
    var profile = new SharedVideoHub.Profile(new Size(1920, 1080), 120, 50, 0, 1);
    return hub.TrySendAsync(profile, target, _ => { },
        (feed, token) => feed.ReadAsync(source, source.Prefix, "H.264 · prueba", token), stop);
}

static async Task EndAsync(Task session, CancellationTokenSource stop)
{
    await stop.CancelAsync();
    try { await session.WaitAsync(TimeSpan.FromSeconds(3)); }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
}

static async Task EventuallyAsync(Func<bool> condition)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    while (!condition()) await Task.Delay(20, timeout.Token);
}

static bool Has(params string[] fragments) => ConnectionLog.Lines.Any(line =>
    fragments.All(fragment => line.Contains(fragment, StringComparison.Ordinal)));

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

// Valid FLV framing suffices here: the production hub parses tags but does not decode AVC.
sealed class FlvSource(bool blocked) : Stream
{
    private readonly TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly byte[] frame = Tag(configuration: false);
    private int offset;
    public int PendingReads;
    private int frames;
    private int ended;
    public int Frames => Volatile.Read(ref frames);
    public byte[] Prefix { get; } = [.. new byte[] { 70, 76, 86, 1, 1, 0, 0, 0, 9, 0, 0, 0, 0 },
        .. Tag(configuration: true), .. Tag(configuration: false)];
    public void Resume() => resume.TrySetResult();
    public void StopOutput()
    {
        Volatile.Write(ref ended, 1);
        Resume();
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref PendingReads);
        try
        {
            if (blocked) await resume.Task.WaitAsync(cancellationToken);
            if (Volatile.Read(ref ended) != 0) return 0;
            if (offset == 0) await Task.Delay(1, cancellationToken);
            int count = Math.Min(buffer.Length, frame.Length - offset);
            frame.AsMemory(offset, count).CopyTo(buffer);
            offset += count;
            if (offset == frame.Length) { offset = 0; Interlocked.Increment(ref frames); }
            return count;
        }
        finally { Interlocked.Decrement(ref PendingReads); }
    }
    private static byte[] Tag(bool configuration)
    {
        var data = new byte[11 + 5 + 4];
        data[0] = 9; data[3] = 5; data[11] = 0x17; data[12] = configuration ? (byte)0 : (byte)1;
        return data;
    }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

sealed class BlockedWriteStream : MemoryStream
{
    public int PendingWrites;
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref PendingWrites);
        try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
        finally { Interlocked.Decrement(ref PendingWrites); }
    }
}

namespace RemotePlay
{
    // This isolated harness does not load the Windows capture implementation.
    internal enum NvidiaCapture { Automatic, GraphicsCapture, DesktopDuplication }
    internal static class VideoFeed { internal const byte SharedH264 = 2; }
    internal static class Trace { internal static void Note(string text) { } }
    internal static class ConnectionLog
    {
        internal static ConcurrentQueue<string> Lines { get; } = new();
        internal static void Note(string text) => Lines.Enqueue(text);
        internal static void Write(string role, string stage, Exception ex) => Lines.Enqueue($"{role} {stage}: {ex}");
    }
}
