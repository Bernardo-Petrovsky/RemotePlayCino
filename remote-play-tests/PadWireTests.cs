using RemotePlay;
using Xunit;

public class PadWireTests
{
    [Fact]
    public void ClientPacketSize_PerProtocol()
    {
        Assert.Equal(13, PadWire.ClientPacketSize(false, false));
        Assert.Equal(21, PadWire.ClientPacketSize(true, false));
        Assert.Equal(34, PadWire.ClientPacketSize(true, true));
    }

    [Fact]
    public void HostReplySize_PerProtocol()
    {
        Assert.Equal(9, PadWire.HostReplySize(false));
        Assert.Equal(11, PadWire.HostReplySize(true));
    }

    [Fact]
    public void HostReply_RoundTrip()
    {
        var buffer = new byte[PadWire.HostReplySize(true)];
        PadWire.WriteReply(buffer, 123456789, GuestDevices.Pad, 200, 7);
        Assert.Equal((123456789L, GuestDevices.Pad, (byte)200, (byte)7), PadWire.ReadReply(buffer));
    }

    [Fact]
    public void HostReply_Legacy_HasNoMotors()
    {
        var buffer = new byte[PadWire.HostReplySize(false)];
        PadWire.WriteReply(buffer, -5, GuestDevices.Pad, 200, 7);
        Assert.Equal((-5L, GuestDevices.Pad, (byte)0, (byte)0), PadWire.ReadReply(buffer));
    }
}
