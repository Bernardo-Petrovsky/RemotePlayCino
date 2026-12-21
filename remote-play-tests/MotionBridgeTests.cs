using RemotePlay;
using Xunit;

public class MotionBridgeTests
{
    [Fact]
    public async Task ResetOnlyClearsValidRoutes()
    {
        using var listener = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        using var bridge = new MotionBridge(((System.Net.IPEndPoint)listener.Client.LocalEndPoint!).Port);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        foreach (int invalid in new[] {-1,4,128,256}) bridge.Reset(invalid);
        bridge.Reset(2);
        bridge.Reset(133);
        Assert.Equal("RPR1"u8.ToArray().Append((byte)2), (await listener.ReceiveAsync(stop.Token)).Buffer);
        Assert.Equal("RPR2"u8.ToArray().Append((byte)133), (await listener.ReceiveAsync(stop.Token)).Buffer);
    }
    [Fact]
    public void EightIndependentBusRoutesKeepLegacySlotsSeparate()
    {
        for (int serial = 1; serial <= 8; ++serial)
        {
            int route = 128 + serial;
            var reading = MotionBridge.Encode(route, new MotionSample(16, 0, 0, 0, 8192, 0));
            var identity = MotionBridge.EncodeIdentity(route, new PadIdentity(2, JoyConSides.Both));
            Assert.Equal("RPM2"u8.ToArray(), reading[..4]);
            Assert.Equal("RPI2"u8.ToArray(), identity[..4]);
            Assert.Equal((byte)route, reading[4]);
            Assert.Equal((byte)route, identity[4]);
        }
    }
    [Fact]
    public void Encode_Layout()
    {
        byte[] packet = MotionBridge.Encode(2, new MotionSample(16, 0, 0, 0, 8192, 0));
        Assert.Equal(17, packet.Length);
        Assert.Equal(new byte[] { 0x52, 0x50, 0x4D, 0x31, 0x02 }, packet[..5]);
        Assert.Equal(new byte[] { 0x10, 0x00 }, packet[5..7]);
        Assert.Equal(new byte[] { 0x00, 0x20 }, packet[13..15]);
    }
}
