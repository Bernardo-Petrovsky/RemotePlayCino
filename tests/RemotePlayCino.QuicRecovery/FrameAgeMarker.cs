using System.Runtime.InteropServices;

namespace RemotePlay;

// An opt-in test pattern carried by the pixels, with a magic word, frame ID, CRC and inverse row.
internal static class FrameAgeMarker
{
    internal enum Failure { None, Size, InverseRow, Magic, Crc }
    private const ushort Magic = 0xC93A;
    internal const int Bits = 64;

    internal static void Draw(Graphics graphics, Size size, uint id)
    {
        ulong word = ((ulong)Magic << 48) | ((ulong)id << 16) | Crc(id);
        float cellWidth = size.Width / 128f, cellHeight = size.Height / 32f;
        float left = size.Width / 32f, top = size.Height / 32f;
        for (int bit = 0; bit < Bits; bit++)
        {
            bool white = ((word >> (Bits - 1 - bit)) & 1) != 0;
            graphics.FillRectangle(white ? Brushes.White : Brushes.Black, left + bit * cellWidth, top, cellWidth, cellHeight);
            graphics.FillRectangle(white ? Brushes.Black : Brushes.White, left + bit * cellWidth, top + cellHeight, cellWidth, cellHeight);
        }
    }

    internal static bool TryRead(VideoFrame frame, out uint id)
        => TryRead(frame, out id, out _);

    internal static bool TryRead(VideoFrame frame, out uint id, out Failure failure)
    {
        id = 0;
        failure = Failure.None;
        if (frame.Width < 256 || frame.Height < 128) { failure = Failure.Size; return false; }
        ulong word = 0;
        for (int bit = 0; bit < Bits; bit++)
        {
            int x = (int)(frame.Width * (1.0 / 32 + (bit + .5) / 128));
            int y = (int)(frame.Height * (1.0 / 32 + .5 / 32));
            int inverseY = (int)(frame.Height * (1.0 / 32 + 1.5 / 32));
            bool value = Brightness(frame, x, y) >= 128;
            if (value == (Brightness(frame, x, inverseY) >= 128)) { failure = Failure.InverseRow; return false; }
            word = (word << 1) | (value ? 1ul : 0ul);
        }
        if ((ushort)(word >> 48) != Magic) { failure = Failure.Magic; return false; }
        uint candidate = (uint)(word >> 16);
        if ((ushort)word != Crc(candidate)) { failure = Failure.Crc; return false; }
        id = candidate;
        return true;
    }

    private static int Brightness(VideoFrame frame, int x, int y)
    {
        if (frame.PixelAddress == IntPtr.Zero)
        {
            Color color = frame.Image.GetPixel(x, y);
            return (color.R + color.G + color.B) / 3;
        }
        int offset = checked((y * frame.Width + x) * (frame.BitsPerPixel / 8));
        return (Marshal.ReadByte(frame.PixelAddress, offset) + Marshal.ReadByte(frame.PixelAddress, offset + 1) +
            Marshal.ReadByte(frame.PixelAddress, offset + 2)) / 3;
    }

    internal static int[] ReferenceLevels(VideoFrame frame) => Enumerable.Range(0, 4).SelectMany(bit => new[]
    {
        Brightness(frame, (int)(frame.Width * (1.0 / 32 + (bit + .5) / 128)), (int)(frame.Height * (1.0 / 32 + .5 / 32))),
        Brightness(frame, (int)(frame.Width * (1.0 / 32 + (bit + .5) / 128)), (int)(frame.Height * (1.0 / 32 + 1.5 / 32)))
    }).ToArray();

    private static ushort Crc(uint value)
    {
        ushort crc = 0xFFFF;
        for (int shift = 24; shift >= 0; shift -= 8)
        {
            crc ^= (ushort)(((value >> shift) & 255) << 8);
            for (int bit = 0; bit < 8; bit++)
                crc = (ushort)((crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1);
        }
        return crc;
    }
}
