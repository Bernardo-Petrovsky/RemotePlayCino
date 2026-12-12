using System.Diagnostics;
using System.IO.MemoryMappedFiles;

namespace RemotePlay;

internal sealed class NextSyncMotion : IDisposable
{
    private const int SlotSize = 32;
    private readonly Lock gate = new();
    private MemoryMappedViewAccessor? view;

    internal NextSyncMotion(int publisher)
    {
        try
        {
            using var mapping = MemoryMappedFile.OpenExisting($@"Local\NextSync.JoyConMotion.v1.{publisher}",
                MemoryMappedFileRights.Read);
            view = mapping.CreateViewAccessor(0, 4 * SlotSize, MemoryMappedFileAccess.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // NextSync may be older, or it may have closed since publishing its identity.
        }
    }

    internal bool Available => view is not null;

    internal MotionSample? Read(int slot, PadIdentity identity, bool upright = false)
    {
        lock (gate)
        {
            if (view is not { } source || (uint)slot >= 4) return null;
            long offset = slot * SlotSize;
            uint sequence = source.ReadUInt32(offset);
            if ((sequence & 1) != 0) return null;
            Thread.MemoryBarrier();
            uint kind = source.ReadUInt32(offset + 4);
            double stamp = source.ReadDouble(offset + 8);
            var sample = new MotionSample(source.ReadInt16(offset + 16), source.ReadInt16(offset + 18),
                source.ReadInt16(offset + 20), source.ReadInt16(offset + 22),
                source.ReadInt16(offset + 24), source.ReadInt16(offset + 26));
            Thread.MemoryBarrier();
            double age = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - stamp;
            if (source.ReadUInt32(offset) != sequence || kind != identity.Encode() || !(age is >= 0 and < 0.1))
                return null;
            if (upright) return sample;
            return identity.Sides switch
            {
                JoyConSides.Left => sample.ToHorizontal(true),
                JoyConSides.Right => sample.ToHorizontal(false),
                _ => sample
            };
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            view?.Dispose();
            view = null;
        }
    }
}
