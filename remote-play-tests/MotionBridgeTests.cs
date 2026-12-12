using RemotePlay;
using Xunit;

public class MotionBridgeTests
{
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
