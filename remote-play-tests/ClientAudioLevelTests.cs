using System.Buffers.Binary;
using NAudio.Wave;
using Xunit;

namespace RemotePlay.Tests;

public sealed class ClientAudioLevelTests
{
    [Fact]
    public void ApplyingVolumeAtPlaybackKeepsStereoAndRestoresVolumeAfterMute()
    {
        var level = new ClientAudioLevel();
        var playback = new PcmPlaybackBuffer(new WaveFormat(48000, 16, 2), level: level);
        byte[] frame = [0xe8, 0x03, 0x18, 0xfc]; // +1000 left, -1000 right.
        var output = new byte[8];

        playback.AddSamples(frame, 0, frame.Length);
        level.Volume = 40;
        Assert.Equal(8, playback.Read(output, 0, output.Length));
        Assert.Equal(400, BinaryPrimitives.ReadInt16LittleEndian(output));
        Assert.Equal(-400, BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(2)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(4)));

        playback.AddSamples(frame, 0, frame.Length);
        level.Muted = true;
        playback.Read(output, 0, output.Length);
        Assert.All(output, sample => Assert.Equal(0, sample));

        playback.AddSamples(frame, 0, frame.Length);
        level.Muted = false;
        playback.Read(output, 0, output.Length);
        Assert.Equal(400, BinaryPrimitives.ReadInt16LittleEndian(output));
        Assert.Equal(-400, BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(2)));
    }
}