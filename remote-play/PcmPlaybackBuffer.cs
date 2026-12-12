using System.Buffers;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace RemotePlay;

internal sealed class ClientAudioLevel
{
    private int volume = 100;
    private int muted;
    internal int Volume { get => Volatile.Read(ref volume); set => Volatile.Write(ref volume, Math.Clamp(value, 0, 100)); }
    internal bool Muted { get => Volatile.Read(ref muted) != 0; set => Volatile.Write(ref muted, value ? 1 : 0); }

    internal void Apply(Span<byte> pcm)
    {
        int gain = Muted ? 0 : Volume;
        if (gain == 100) return;
        if (gain == 0)
        {
            pcm.Clear();
            return;
        }
        Span<short> samples = MemoryMarshal.Cast<byte, short>(pcm);
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)(samples[i] * gain / 100);
    }
}

// Stream reads may end inside a PCM sample. Only complete interleaved frames reach the speaker.
internal sealed class PcmPlaybackBuffer : IWaveProvider
{
    private readonly Lock gate = new();
    private readonly BufferedWaveProvider playback;
    private readonly byte[] partial;
    private readonly int recoveryBytes;
    private int pending;
    private readonly ClientAudioLevel? level;

    internal PcmPlaybackBuffer(WaveFormat format, int capacityMilliseconds = 120, int recoveryMilliseconds = 40,
        ClientAudioLevel? level = null)
    {
        if (format.Encoding != WaveFormatEncoding.Pcm || format.BitsPerSample != 16 || format.Channels is < 1 or > 2)
            throw new ArgumentException("Se requiere audio PCM de 16 bits mono o estéreo.", nameof(format));
        if (capacityMilliseconds < 1 || recoveryMilliseconds < 1 || recoveryMilliseconds > capacityMilliseconds)
            throw new ArgumentOutOfRangeException(nameof(capacityMilliseconds));
        this.level = level;
        int capacity = BytesFor(format, capacityMilliseconds);
        recoveryBytes = Math.Min(capacity, BytesFor(format, recoveryMilliseconds));
        partial = new byte[format.BlockAlign];
        playback = new BufferedWaveProvider(format)
        { BufferLength = capacity, DiscardOnBufferOverflow = false, ReadFully = false };
    }

    public WaveFormat WaveFormat => playback.WaveFormat;
    internal int BufferedBytes { get { lock (gate) return playback.BufferedBytes; } }

    private static int BytesFor(WaveFormat format, int milliseconds) =>
        checked(Math.Max(1, (int)((long)format.SampleRate * milliseconds / 1000)) * format.BlockAlign);

    internal void AddSamples(byte[] source, int offset, int count)
    {
        ReadOnlySpan<byte> input = source.AsSpan(offset, count);
        lock (gate)
        {
            int complete = checked(pending + count) / partial.Length * partial.Length;
            if (complete == 0)
            {
                input.CopyTo(partial.AsSpan(pending));
                pending += count;
                return;
            }
            byte[] joined = ArrayPool<byte>.Shared.Rent(complete);
            try
            {
                partial.AsSpan(0, pending).CopyTo(joined);
                int consumed = complete - pending;
                input[..consumed].CopyTo(joined.AsSpan(pending));
                pending = input.Length - consumed;
                input[consumed..].CopyTo(partial);
                int start = 0;
                int length = complete;
                if (playback.BufferedBytes + (long)complete > playback.BufferLength)
                {
                    // A delayed burst must not replay a long backlog or discard half a stereo frame.
                    playback.ClearBuffer();
                    length = Math.Min(complete, recoveryBytes);
                    start = complete - length;
                }
                playback.AddSamples(joined, start, length);
            }
            finally { ArrayPool<byte>.Shared.Return(joined, clearArray: true); }
        }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        _ = buffer.AsSpan(offset, count); // Validate before consuming queued data.
        if (count % partial.Length != 0)
            throw new ArgumentException("La reproducción debe pedir fotogramas de audio completos.", nameof(count));
        int received;
        lock (gate)
            received = playback.Read(buffer, offset, count);
        level?.Apply(buffer.AsSpan(offset, received));
        buffer.AsSpan(offset + received, count - received).Clear();
        return count;
    }
}
