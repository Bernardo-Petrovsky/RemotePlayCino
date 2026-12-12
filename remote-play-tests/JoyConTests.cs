using RemotePlay;
using Xunit;

public class JoyConTests
{
    [Fact]
    public void NextSyncHalvesCanFormAPairAndRestoreUprightSticksAndButtons()
    {
        using var left = new VirtualHalf(0) { State = new((ushort)(PadButtons.A | PadButtons.Back), 255, 90, 120, -240, 0, 0) };
        using var right = new VirtualHalf(1) { State = new((ushort)(PadButtons.X | PadButtons.Start | PadButtons.LS), 255, 80, 300, -400, 0, 0) };
        var l = new NextSyncIdentity.NamedPad(left, new PadIdentity(1, JoyConSides.Left), null);
        var r = new NextSyncIdentity.NamedPad(right, new PadIdentity(1, JoyConSides.Right), null);
        JoyConPair pair = Assert.Single(JoyConPair.Discover([l, r], []));
        Assert.Equal(new PadIdentity(1, JoyConSides.Both), pair.Identity);
        Assert.Equal(new PadState((ushort)(PadButtons.Left | PadButtons.Back | PadButtons.LB |
            PadButtons.A | PadButtons.Start | PadButtons.RS | PadButtons.RB), 90, 80, -240, -120, 400, 300), pair.Poll());
        Assert.Same(pair, Assert.Single(JoyConPair.Discover([l, r], [pair])));
        right.State = null;
        Assert.Null(pair.Poll());
    }

    [Fact]
    public void NextSyncWholePairIsNotMistakenForAnotherHalf()
    {
        using var pad = new VirtualHalf(0);
        var combined = new NextSyncIdentity.NamedPad(pad, new PadIdentity(2, JoyConSides.Both), null);
        Assert.Null(combined.JoyCon);
        Assert.Empty(JoyConPair.Discover([combined], []));
    }

    [Fact]
    public void MissingPublishedSlotsExcludeAlreadyRepresentedAndUnpublishedXboxPads()
    {
        using var left = new VirtualHalf(0);
        Assert.Equal(new[] { 2 }, NextSyncIdentity.MissingSlots([left], [0, 2]));
        Assert.Empty(NextSyncIdentity.MissingSlots([left], [0]));
        Assert.Empty(NextSyncIdentity.MissingSlots([left], [-1, 4]));
    }

    private sealed class VirtualHalf(int slot) : ControllerDevice($"virtual:{slot}", "Xbox", false, slot)
    {
        internal override bool CanUseNextSyncIdentity => true;
        internal PadState? State { get; set; } = default(PadState);
        internal override PadState? Poll() => State;
        protected override void Dispose(bool disposing) { }
    }

    [Fact]
    public void PairRequiresOppositeSidesOfTheSameGeneration()
    {
        using var left = new Half("left", 0x2006);
        using var right = new Half("right", 0x2007);
        using var right2 = new Half("right2", 0x2066);
        Assert.Null(JoyConIdentity.FromUsb(0x054c, 0x2006));
        Assert.Empty(JoyConPair.Discover([left, right2], []));
        JoyConPair pair = Assert.Single(JoyConPair.Discover([left, right, right2], []));
        Assert.Same(pair, Assert.Single(JoyConPair.Discover([left, right], [pair])));
        Assert.Empty(JoyConPair.Discover([left], [pair]));
        using var reconnected = new Half("right", 0x2007);
        JoyConPair replacement = Assert.Single(JoyConPair.Discover([left, reconnected], [pair]));
        Assert.Equal(pair.Key, replacement.Key);
        Assert.NotSame(pair, replacement);
    }

    [Fact]
    public void PairKeepsBothSticksAndClearsWhenEitherHalfDisconnects()
    {
        using var left = new Half("left", 0x2067) { State = new((ushort)PadButtons.Up, 70, 0, 100, -200, 0, 0) };
        using var right = new Half("right", 0x2066) { State = new((ushort)PadButtons.A, 0, 80, 0, 0, 300, -400) };
        using JoyConPair pair = Assert.Single(JoyConPair.Discover([left, right], []));
        var expected = new PadState((ushort)(PadButtons.Up | PadButtons.A), 70, 80, 100, -200, 300, -400);
        Assert.Equal(expected, pair.Poll());
        byte[] packet = new byte[PadState.PacketSize];
        PadState.Write(packet, pair.Poll());
        Assert.Equal(expected, PadState.Read(packet));
        pair.Rumble(21, 42);
        Assert.Equal(((byte)21, (byte)42), left.Motors);
        Assert.Equal(left.Motors, right.Motors);
        right.State = null;
        Assert.Null(pair.Poll());
        pair.Dispose();
        Assert.NotNull(left.Poll());
    }

    [Fact]
    public void SeparateHalvesRotateTheStickAndMapFaceAndRailButtons()
    {
        PadState left = JoyConIdentity.ToHorizontal(true,
            new((ushort)(PadButtons.Left | PadButtons.LB), 127, 0, 1200, short.MinValue, 0, 0), 1u << 19);
        Assert.Equal(new PadState((ushort)(PadButtons.A | PadButtons.RB), 255, 127, short.MaxValue, 1200, 0, 0), left);
        PadState right = JoyConIdentity.ToHorizontal(false,
            new((ushort)(PadButtons.B | PadButtons.RS), 0, 200, 0, 0, -300, 400), 1u << 18);
        Assert.Equal(new PadState((ushort)(PadButtons.A | PadButtons.LS | PadButtons.LB), 0, 200, 400, 300, 0, 0), right);
    }

    private sealed class Half(string key, ushort product) : ControllerDevice(key, key, true, -1)
    {
        internal override JoyConIdentity? JoyCon => JoyConIdentity.FromUsb(0x057e, product);
        internal PadState? State { get; set; } = default(PadState);
        internal (byte, byte) Motors { get; private set; }
        internal override PadState? Poll() => State;
        internal override void Rumble(byte low, byte high) => Motors = (low, high);
        protected override void Dispose(bool disposing) => State = null;
    }
}
