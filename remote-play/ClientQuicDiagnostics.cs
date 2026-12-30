using System.Buffers.Binary;
using System.Globalization;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace RemotePlay;

internal sealed class ClientQuicDiagnostics : IDisposable
{
    // MsQuic 2.4 manifested connection events. Keep just loss/recovery and final transport stats.
    private static readonly Guid Provider = new("ff15e657-4f26-570e-88ab-0796b258d11c");
    private const int ConnectionCreated = 5120;
    private const int PacketLost = 5166;
    private const int PacketStats = 5174;
    private const int ConnectionStats = 5194;
    private const int HistorySeconds = 1800;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private sealed class Sample
    {
        internal int Loss, Probes, Pings;
        internal double RttSum;
        internal ulong? Sent, Suspected, Spurious, Received, RttMicros;
    }

    private readonly string directory;
    private readonly string id = Guid.NewGuid().ToString("N");
    private readonly DateTime started = DateTime.UtcNow;
    private readonly Lock gate = new();
    private readonly Sample?[] samples = new Sample[HistorySeconds];
    private readonly long[] seconds = new long[HistorySeconds];
    private TraceEventSession? session;
    private ulong? connection;
    private long latestSecond;
    private int? eventsLost;
    private string capture = "sin_eventos";
    private string TracePath => Path.Combine(Path.GetTempPath(), $"RemotePlayCino-QUIC-{id}.etl");

    internal ClientQuicDiagnostics(string directory)
    {
        this.directory = directory;
        try
        {
            session = new TraceEventSession($"RemotePlayCino-QUIC-{id}", TracePath)
            {
                BufferSizeMB = 4, CircularBufferMB = 16
            };
            session.EnableProvider(Provider, TraceEventLevel.Informational, 0x20, new TraceEventProviderOptions
            {
                ProcessIDFilter = [Environment.ProcessId],
                EventIDsToEnable = [ConnectionCreated, PacketLost, PacketStats, ConnectionStats]
            });
        }
        catch (Exception ex)
        {
            capture = "no_disponible";
            ConnectionLog.Note($"Cliente · diagnóstico ETW no disponible ({ex.GetType().Name}).");
            Dispose();
        }
    }

    internal void ObserveRtt(double milliseconds)
    {
        if (!double.IsFinite(milliseconds) || milliseconds < 0 || milliseconds > 5000)
            return;
        lock (gate)
        {
            Sample? sample = At(DateTime.UtcNow);
            if (sample is not null)
            {
                sample.RttSum += milliseconds;
                sample.Pings++;
            }
        }
    }

    internal void Finish(ConnectionStage stage, string outcome, Exception? failure = null)
    {
        try
        {
            if (session is not null)
            {
                try
                {
                    StopCapture();
                    using var source = new ETWTraceEventSource(TracePath);
                    source.AllEvents += Collect;
                    source.Process();
                    eventsLost = source.EventsLost;
                }
                catch (Exception ex)
                {
                    capture = "incompleta";
                    ConnectionLog.Note($"Cliente · lectura de diagnóstico QUIC incompleta ({ex.GetType().Name}).");
                }
            }
            Save(stage, outcome, failure);
        }
        catch (Exception ex)
        {
            ConnectionLog.Note($"Cliente · no se pudo guardar el diagnóstico QUIC ({ex.GetType().Name}).");
        }
    }

    private void Collect(TraceEvent data)
    {
        if (data.ProcessID != Environment.ProcessId || data.ProviderGuid != Provider)
            return;
        int eventId = (int)data.ID;
        int required = eventId switch
        {
            ConnectionCreated => 12, PacketLost => 18, PacketStats => 40, ConnectionStats => 16, _ => 0
        };
        if (required == 0 || data.EventDataLength < required)
            return;

        // The Windows portable build uses the x64 layout, including the 8-byte connection pointer.
        ReadOnlySpan<byte> bytes = data.EventData();
        ulong owner = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        if (eventId == ConnectionCreated)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]) == 0)
                connection ??= owner;
            return;
        }
        if (owner != connection)
            return;
        capture = "disponible";
        Sample? sample = At(data.TimeStamp.ToUniversalTime());
        if (sample is null)
            return;

        switch (eventId)
        {
            case PacketLost when bytes[17] == 2: // PTO probe schedules retransmission of eligible frames.
                sample.Probes++;
                break;
            case PacketLost when bytes[17] is 0 or 1: // RACK or FACK.
                sample.Loss++;
                break;
            case PacketStats:
                sample.Sent = BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]);
                sample.Suspected = BinaryPrimitives.ReadUInt64LittleEndian(bytes[16..]);
                sample.Spurious = BinaryPrimitives.ReadUInt64LittleEndian(bytes[24..]);
                sample.Received = BinaryPrimitives.ReadUInt64LittleEndian(bytes[32..]);
                break;
            case ConnectionStats:
                sample.RttMicros = BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]);
                break;
        }
    }

    private Sample? At(DateTime time)
    {
        long second = Math.Max(0, (long)(time - started).TotalSeconds);
        latestSecond = Math.Max(latestSecond, second);
        if (second <= latestSecond - HistorySeconds)
            return null;
        int slot = (int)(second % HistorySeconds);
        if (seconds[slot] != second)
        {
            seconds[slot] = second;
            samples[slot] = null;
        }
        return samples[slot] ??= new Sample();
    }

    private void Save(ConnectionStage stage, string outcome, Exception? failure)
    {
        Directory.CreateDirectory(directory);
        string filename = $"quic-cliente-{started:yyyyMMdd-HHmmss}-{id[..8]}.csv";
        string path = Path.Combine(directory, filename);
        string temporary = path + ".tmp";
        try
        {
            using (var csv = new StreamWriter(temporary))
                WriteSamples(csv, stage, outcome, failure);
            File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
        ConnectionLog.Note($"Cliente · diagnóstico QUIC guardado en DiagnosticoQUIC/{filename}.");
    }

    private void WriteSamples(TextWriter csv, ConnectionStage stage, string outcome, Exception? failure)
    {
        // Fixed words and numbers only: an exception message may carry an address.
        string reason = failure is null ? "" : ConnectionHealth.Category(failure);
        var (network, code) = ConnectionHealth.Network(failure);
        string cause = string.Create(Invariant, $"{reason},{(long)(DateTime.UtcNow - started).TotalMilliseconds},{network},{code}");
        csv.WriteLine("utc_inicio,segundo,resultado,etapa,etw,eventos_etw_perdidos,rtt_red_ms,rtt_quic_ms,marcados_perdidos,sondeos_reenvio,paquetes_enviados_total,perdidas_sospechadas_total,perdidas_espurias_total,paquetes_recibidos_total,motivo,duracion_ms,error_red,codigo_quic");
        bool wroteSample = false;
        for (long second = Math.Max(0, latestSecond - HistorySeconds + 1); second <= latestSecond; second++)
        {
            int slot = (int)(second % HistorySeconds);
            if (seconds[slot] != second || samples[slot] is not { } item)
                continue;
            double? rtt = item.Pings == 0 ? null : item.RttSum / item.Pings;
            csv.WriteLine(string.Create(Invariant, $"{started:O},{second},{outcome},{stage},{capture},{eventsLost},{Number(rtt)},{Number(item.RttMicros / 1000.0)},{EtwCount(item.Loss)},{EtwCount(item.Probes)},{item.Sent},{item.Suspected},{item.Spurious},{item.Received},{cause}"));
            wroteSample = true;
        }
        if (!wroteSample)
            csv.WriteLine(string.Create(Invariant, $"{started:O},,{outcome},{stage},{capture},{eventsLost},,,,,,,,,{cause}"));
    }

    private static string? Number(double? value) => value?.ToString("0.000", Invariant);
    private int? EtwCount(int value) => capture == "disponible" ? value : null;

    private void StopCapture()
    {
        TraceEventSession? active = session;
        session = null;
        active?.Dispose();
    }

    public void Dispose()
    {
        try { StopCapture(); }
        catch (Exception ex) { ConnectionLog.Note($"Cliente · cierre de ETW ({ex.GetType().Name})."); }
        try { File.Delete(TracePath); }
        catch (Exception ex) { ConnectionLog.Note($"Cliente · limpieza de diagnóstico QUIC ({ex.GetType().Name})."); }
    }
}
