using System.Media;
using System.Text;
using System.Threading.Channels;

namespace RemotePlay;

internal enum HostNotice { JoinRequest, Disconnected, Expelled }

internal static class HostNotificationAudio
{
    private const int SampleRate = 24_000;
    private static readonly Channel<HostNotice> Queue = Channel.CreateBounded<HostNotice>(
        new BoundedChannelOptions(12) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private static readonly Lazy<Task> Worker = new(() => Task.Run(PlayQueueAsync));

    internal static void Play(HostNotice notice)
    {
        _ = Worker.Value;
        Queue.Writer.TryWrite(notice);
    }

    private static async Task PlayQueueAsync()
    {
        await foreach (HostNotice notice in Queue.Reader.ReadAllAsync())
        {
            try
            {
                using var wav = new MemoryStream(BuildWave(notice), writable: false);
                using var player = new SoundPlayer(wav);
                player.PlaySync();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or
                TimeoutException or System.ComponentModel.Win32Exception)
            {
                Trace.Note($"Aviso de audio del anfitrión no disponible ({ex.GetType().Name}).");
            }
        }
    }

    internal static byte[] BuildWave(HostNotice notice)
    {
        (int Hertz, int Milliseconds)[] notes = notice switch
        {
            HostNotice.JoinRequest => [(660, 95), (0, 35), (880, 145)],
            HostNotice.Disconnected => [(490, 115), (0, 40), (330, 175)],
            HostNotice.Expelled => [(250, 75), (0, 45), (250, 75), (0, 45), (250, 95)],
            _ => throw new ArgumentOutOfRangeException(nameof(notice))
        };
        int samples = notes.Sum(note => note.Milliseconds * SampleRate / 1000);
        using var wav = new MemoryStream();
        using var writer = new BinaryWriter(wav, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples * sizeof(short));
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)1); // Mono
        writer.Write(SampleRate);
        writer.Write(SampleRate * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples * sizeof(short));
        const int fade = SampleRate / 125;
        foreach ((int frequency, int milliseconds) in notes)
        {
            int length = milliseconds * SampleRate / 1000;
            double phaseStep = Math.Tau * frequency / SampleRate;
            for (int i = 0; i < length; i++)
            {
                double envelope = Math.Min(1.0, Math.Min(i, length - 1 - i) / (double)fade);
                writer.Write((short)(6500 * envelope * Math.Sin(i * phaseStep)));
            }
        }
        return wav.ToArray();
    }
}
