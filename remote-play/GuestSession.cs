using System.Text;
using System.Diagnostics;

namespace RemotePlay;

[Flags]
internal enum GuestDevices { None = 0, Pad = 1, Keyboard = 2, Mouse = 4, Desktop = Keyboard | Mouse }

internal sealed record GuestPerformance(double Fps, double? RttMs, long SampledAt)
{
    private const int UnknownRtt = ushort.MaxValue;
    private const int MaxFpsTenths = 2400;
    private const int MaxRttTenths = 50_000;

    internal bool IsFresh => Stopwatch.GetElapsedTime(SampledAt) < TimeSpan.FromSeconds(4);

    // Positive control timestamps still request a ping; negative values carry a sample in protocol 7.
    internal long Encode()
    {
        int fps = (int)Math.Round(Math.Clamp(Fps * 10, 0, MaxFpsTenths));
        int rtt = RttMs is { } ms ? (int)Math.Round(Math.Clamp(ms * 10, 0, MaxRttTenths)) : UnknownRtt;
        return -1L - ((long)rtt << 16) - fps;
    }

    internal static GuestPerformance? Decode(long stamp)
    {
        if (stamp < -(1L << 32) || stamp >= 0)
            return null;
        long packed = -1 - stamp;
        int fps = (int)(packed & ushort.MaxValue);
        int rtt = (int)(packed >> 16);
        if (fps > MaxFpsTenths || (rtt > MaxRttTenths && rtt != UnknownRtt))
            return null;
        return new GuestPerformance(fps / 10.0, rtt == UnknownRtt ? null : rtt / 10.0, Stopwatch.GetTimestamp());
    }
}

internal sealed record GuestVideoProfile(VideoQuality Requested, VideoQuality Effective);

internal sealed class GuestSession(string name, string endpoint, GuestDevices defaults, bool requestedInput,
    bool managed, CancellationTokenSource cancellation, bool supportsLiveVideo = false, HostMousePriority? mousePriority = null,
    bool supportsPerformance = false, bool approvalPrompted = false, Func<Task>? signalKick = null)
{
    internal const int Limit = 8;
    internal const int NameBytes = 96;
    internal Lock Gate { get; } = new();
    internal string Name { get; } = name;
    internal string Endpoint { get; } = endpoint;
    internal bool SupportsLiveVideo { get; } = supportsLiveVideo;
    internal bool SupportsPerformance { get; } = supportsPerformance;
    internal bool ApprovalPrompted { get; } = approvalPrompted;
    internal long ConnectedAt { get; private set; }
    private GuestPerformance? performance;
    private GuestPerformance? lastLatency;
    private GuestVideoProfile? videoProfile;
    internal GuestPerformance? LastLatency => Volatile.Read(ref lastLatency);
    internal GuestVideoProfile? VideoProfile => Volatile.Read(ref videoProfile);
    internal void SetVideoProfile(VideoQuality requested, VideoQuality effective) =>
        Volatile.Write(ref videoProfile, new GuestVideoProfile(requested, effective));
    internal UploadMeter Upload { get; } = new();
    private long sentFrames;
    private int measuresSentFrames;
    // This count reflects complete frames submitted to QUIC. Only the client can report presentation.
    internal void TrackSentFrames() => Volatile.Write(ref measuresSentFrames, 1);
    internal void RecordSentFrame() => Interlocked.Increment(ref sentFrames);
    internal double? TakeSentFps(TimeSpan interval)
    {
        long frames = Interlocked.Exchange(ref sentFrames, 0);
        return interval > TimeSpan.Zero && Volatile.Read(ref measuresSentFrames) != 0 ? frames / interval.TotalSeconds : null;
    }
    internal GuestPerformance? Performance => Volatile.Read(ref performance) is { IsFresh: true } sample ? sample : null;
    internal void MarkConnected() => ConnectedAt = Stopwatch.GetTimestamp();
    internal void ReportPerformance(GuestPerformance value)
    {
        if (value.RttMs is not null)
            Volatile.Write(ref lastLatency, value);
        Volatile.Write(ref performance, value);
    }
    internal HostMousePriority? MousePriority { get; } = mousePriority;
    internal GuestDevices EffectiveDesktopPermissions => MousePriority?.Active == true
        ? Permissions & GuestDevices.Keyboard : Permissions & GuestDevices.Desktop;
    internal bool CanManageDesktop { get; } = requestedInput && (managed || (defaults & GuestDevices.Desktop) != GuestDevices.None);
    internal bool InputConnected { get; set; }
    internal bool InputPaused { get; private set; }
    // Caller holds Gate. Release only this guest's held keys, leaving grants intact.
    internal void PauseInput()
    {
        if (InputPaused) return;
        InputPaused = true;
        Revoked?.Invoke(GuestDevices.Desktop);
    }

    internal void ResumeInput() => InputPaused = false;
    internal GuestDevices Permissions { get; private set; } = defaults;
    internal Action<GuestDevices>? Revoked { get; set; }
    internal bool Closing { get; private set; }
    private Task kick = Task.CompletedTask;
    private bool kicked;
    internal bool WasKicked { get { lock (Gate) return kicked; } }

    internal void SetPermission(GuestDevices device, bool allowed)
    {
        lock (Gate)
        {
            if (Closing)
                return;
            GuestDevices previous = Permissions;
            Permissions = allowed ? previous | device : previous & ~device;
            if ((previous & ~Permissions) != GuestDevices.None)
                Revoked?.Invoke(previous & ~Permissions);
        }
    }

    internal Task KickAsync()
    {
        lock (Gate)
        {
            if (Closing)
                return kick;
            Closing = true;
            kicked = true;
            GuestDevices previous = Permissions;
            Permissions = GuestDevices.None;
            Revoked?.Invoke(previous);
            kick = CloseKickedSessionAsync();
            return kick;
        }
    }

    private async Task CloseKickedSessionAsync()
    {
        try
        {
            if (signalKick is not null)
                await signalKick().WaitAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or ObjectDisposedException)
        { /* The peer may already be gone. */ }
        finally { await cancellation.CancelAsync().ConfigureAwait(false); }
    }

    // The same guest came back on another connection. Ends this one without withdrawing its approval.
    internal async Task ReplaceAsync()
    {
        lock (Gate)
        {
            if (Closing) return;
            Revoked?.Invoke(Permissions);
        }
        try { await cancellation.CancelAsync().ConfigureAwait(false); }
        catch (ObjectDisposedException) { /* It ended on its own meanwhile. */ }
    }

    internal Task Finish()
    {
        lock (Gate)
        {
            Closing = true;
            return kick;
        }
    }

    internal static string CleanName(string? value) =>
        value is null ? "" : string.Concat(value.Where(character => !char.IsControl(character) &&
            char.GetUnicodeCategory(character) != System.Globalization.UnicodeCategory.Format)).Trim();

    internal static byte[] EncodeName(string? value)
    {
        byte[] full = Encoding.UTF8.GetBytes(CleanName(value));
        if (full.Length <= NameBytes)
            return full;
        int length = NameBytes;
        while ((full[length] & 0xC0) == 0x80)
            length--;
        return full[..length];
    }
}
