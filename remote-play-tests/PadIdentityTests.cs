using RemotePlay;
using Xunit;

public class PadIdentityTests
{
    [Theory]
    [InlineData(1, 1, "Joy-Con (L)")]
    [InlineData(1, 2, "Joy-Con (R)")]
    [InlineData(1, 3, "Joy-Con (L + R)")]
    [InlineData(2, 3, "Joy-Con 2 (L + R)")]
    public void Name_AndRoundTrip(int generation, int sides, string name)
    {
        var identity = new PadIdentity(generation, (JoyConSides)sides);
        Assert.Equal(name, identity.Name);
        Assert.Equal(identity, PadIdentity.Decode(identity.Encode()));
    }

    [Fact]
    public void Decode_PlainMotionFlag_IsNoIdentity() => Assert.Null(PadIdentity.Decode(1));

    [Fact]
    public void MotionBlock_CarriesMotionAndIdentity()
    {
        var sample = new MotionSample(16, -16, 3, 0, 8192, -8192);
        var identity = new PadIdentity(2, JoyConSides.Both);
        var block = new byte[MotionSample.WireSize];
        PadWire.WriteMotionBlock(block, sample, identity);
        Assert.Equal(sample, MotionSample.Read(block));
        Assert.Equal(identity, PadWire.ReadIdentity(block));
    }

    [Fact]
    public void MotionBlock_IdentityWithoutMotion_ReadsNoMotion()
    {
        var block = new byte[MotionSample.WireSize];
        PadWire.WriteMotionBlock(block, null, new PadIdentity(1, JoyConSides.Right));
        Assert.Null(MotionSample.Read(block));
        Assert.Equal(new PadIdentity(1, JoyConSides.Right), PadWire.ReadIdentity(block));
    }

    [Fact]
    public void MotionBlock_WithoutIdentity_IsUnchangedFromBefore()
    {
        var block = new byte[MotionSample.WireSize];
        PadWire.WriteMotionBlock(block, new MotionSample(1, 2, 3, 4, 5, 6), null);
        Assert.Equal(1, block[0]);
        Assert.Null(PadWire.ReadIdentity(block));
    }

    [Theory]
    [InlineData(1, 1, "Pro Controller")]
    [InlineData(2, 1, "Pro Controller 2")]
    [InlineData(1, 2, "DualShock 4")]
    [InlineData(2, 2, "DualSense")]
    public void OtherKinds_NameAndRoundTrip(int generation, int kind, string name)
    {
        var identity = new PadIdentity(generation, JoyConSides.None, (PadKind)kind);
        Assert.Equal(name, identity.Name);
        Assert.Equal(identity, PadIdentity.Decode(identity.Encode()));
    }

    [Fact]
    public void OtherKinds_WithJoyConSides_AreRejected() =>
        Assert.Null(PadIdentity.Decode((byte)((1 << 1) | (1 << 3) | (1 << 5))));

    [Fact]
    public void FromSdlType_NamesPlayStationAndPro()
    {
        Assert.Equal("DualShock 4", PadIdentity.FromSdlType(5)?.Name);
        Assert.Equal("DualSense", PadIdentity.FromSdlType(6)?.Name);
        Assert.Equal("Pro Controller", PadIdentity.FromSdlType(7)?.Name);
        Assert.Null(PadIdentity.FromSdlType(2));
    }

    [Fact]
    public void EncodeIdentity_OtherKindAddsAnEighthByte()
    {
        byte[] packet = MotionBridge.EncodeIdentity(1, new PadIdentity(2, JoyConSides.None, PadKind.PlayStation));
        Assert.Equal(new byte[] { 0x52, 0x50, 0x49, 0x31, 0x01, 0x02, 0x00, 0x02 }, packet);
    }

    [Fact]
    public void EncodeIdentity_Layout()
    {
        byte[] packet = MotionBridge.EncodeIdentity(2, new PadIdentity(2, JoyConSides.Both));
        Assert.Equal(new byte[] { 0x52, 0x50, 0x49, 0x31, 0x02, 0x02, 0x03 }, packet);
    }
}
