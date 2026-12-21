using System.Buffers.Binary;

namespace RemotePlay;

internal static class Pcm16Conversion
{
    internal static byte[] Convert(ReadOnlySpan<byte> input, int channels, int blockAlign, bool floating)
    {
        int sampleBytes = floating ? 4 : 2;
        if (channels < 1 || blockAlign < checked(channels * sampleBytes)) throw new ArgumentException("Formato PCM inválido.");
        int frames = input.Length / blockAlign, outputChannels = Math.Min(2, channels);
        byte[] pcm = GC.AllocateUninitializedArray<byte>(checked(frames * outputChannels * 2));
        if (!floating && blockAlign == outputChannels * 2)
        {
            // The capture already supplies PCM16 mono/stereo. Preserve its bytes without decoding every sample.
            input[..pcm.Length].CopyTo(pcm);
            return pcm;
        }
        int offset = 0;
        for (int frame = 0; frame < frames; frame++)
            for (int channel = 0; channel < outputChannels; channel++)
            {
                int at = frame * blockAlign + channel * sampleBytes;
                short sample = floating
                    ? (short)(Math.Clamp(BitConverter.ToSingle(input[at..]), -1f, 1f) * 32767f)
                    : BinaryPrimitives.ReadInt16LittleEndian(input[at..]);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(offset), sample);
                offset += 2;
            }
        return pcm;
    }
}
