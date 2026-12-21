using System.Buffers.Binary;
using RemotePlay;
using Xunit;

public sealed class Pcm16ConversionTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    public void Pcm16MatchesTheExistingSampleConversion(int channels)
    {
        byte[] input = new byte[channels * 2 * 480 + 1];
        new Random(42).NextBytes(input);
        byte[] expected = Reference(input, channels, channels * 2, false);
        Assert.Equal(expected, Pcm16Conversion.Convert(input, channels, channels * 2, false));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    public void FloatClippingAndChannelSelectionArePreserved(int channels)
    {
        float[] samples = [-2f, -1f, -.3f, 0f, .3f, 1f, 2f];
        byte[] input = new byte[channels * 4 * 32];
        for (int at = 0; at < input.Length; at += 4) BitConverter.TryWriteBytes(input.AsSpan(at), samples[at / 4 % samples.Length]);
        Assert.Equal(Reference(input, channels, channels * 4, true), Pcm16Conversion.Convert(input, channels, channels * 4, true));
    }

    [Fact]
    public void PaddedFramesKeepTheirSampleBoundaries()
    {
        byte[] input = [1, 2, 3, 4, 99, 99, 5, 6, 7, 8, 99, 99];
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, Pcm16Conversion.Convert(input, 2, 6, false));
        Assert.Throws<ArgumentException>(() => Pcm16Conversion.Convert(input, 2, 2, false));
    }

    private static byte[] Reference(byte[] input, int channels, int blockAlign, bool floating)
    {
        byte[] pcm = new byte[input.Length / blockAlign * Math.Min(2, channels) * 2];
        int offset = 0;
        for (int frame = 0; frame < input.Length / blockAlign; frame++)
            for (int channel = 0; channel < Math.Min(2, channels); channel++)
            {
                int at = frame * blockAlign + channel * (floating ? 4 : 2);
                short sample = floating ? (short)(Math.Clamp(BitConverter.ToSingle(input, at), -1f, 1f) * 32767f) : BitConverter.ToInt16(input, at);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(offset), sample); offset += 2;
            }
        return pcm;
    }
}
