using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using Xunit;

namespace RemotePlay.Tests;

public class NextSyncMotionTests
{
    [Fact]
    public void VirtualJoyConKeepsIdentityAndReadsOnlyFreshSamplesForItsLayout()
    {
        int publisher = Environment.ProcessId;
        using var mapping = MemoryMappedFile.CreateNew($@"Local\NextSync.JoyConMotion.v1.{publisher}", 128);
        using var writer = mapping.CreateViewAccessor();
        using var reader = new NextSyncMotion(publisher);
        var raw = new MotionSample(100, 200, 300, 400, 500, 600);
        foreach (JoyConSides sides in new[] { JoyConSides.Left, JoyConSides.Right, JoyConSides.Both })
        {
            var identity = new PadIdentity(2, sides);
            var alias = new NextSyncIdentity.NamedPad(new XboxPad(), identity, reader);
            Assert.Equal($"{identity.Name} · NextSync", alias.Name);
            Assert.Equal(identity, alias.Identity);
            writer.Write(0, 1u);
            writer.Write(4, (uint)identity.Encode());
            writer.Write(8, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
            writer.WriteArray<short>(16, [raw.Gx, raw.Gy, raw.Gz, raw.Ax, raw.Ay, raw.Az], 0, 6);
            Assert.Null(alias.Motion);

            MotionSample expected = sides == JoyConSides.Both ? raw : raw.ToHorizontal(sides == JoyConSides.Left);
            writer.Write(8, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
            writer.Write(0, 2u);
            Assert.Equal(expected, alias.Motion);
            Assert.Equal(raw, alias.PairMotion);
            Assert.Null(reader.Read(1, identity));
            Assert.Null(reader.Read(0, new PadIdentity(1, sides)));

            writer.Write(8, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - 1);
            Assert.Null(alias.Motion);
            Assert.Null(alias.PairMotion);
        }
    }

    private sealed class XboxPad() : ControllerDevice("test", "Xbox 360", false, 0)
    {
        internal override PadState? Poll() => null;
        protected override void Dispose(bool disposing) { }
    }
}
