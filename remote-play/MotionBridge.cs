using System.Net;
using System.Net.Sockets;

namespace RemotePlay;

// Sends each guest's motion to NextSync on this PC (UDP, loopback only), tagged with the XInput slot of the guest's virtual pad.
internal sealed class MotionBridge : IDisposable
{
    internal const int DefaultPort = 48125;
    private const int PacketSize = 17;
    private readonly UdpClient client = new();
    private readonly IPEndPoint target;

    internal static MotionBridge Shared { get; } = new();

    internal MotionBridge(int port = DefaultPort) => target = new IPEndPoint(IPAddress.Loopback, port);

    internal static byte[] Encode(int slot, MotionSample sample)
    {
        var packet = new byte[PacketSize];
        (slot >= 129 ? "RPM2"u8 : "RPM1"u8).CopyTo(packet);
        packet[4] = (byte)slot;
        Span<byte> body = stackalloc byte[MotionSample.WireSize];
        MotionSample.Write(body, sample);
        body[1..].CopyTo(packet.AsSpan(5));
        return packet;
    }

    // "RPI1", slot, generation, sides: tells NextSync which kind of Joy-Con the guest of that slot is using.
    // A Pro Controller or PlayStation pad adds an eighth byte, the kind, which older NextSync versions ignore.
    internal static byte[] EncodeIdentity(int slot, PadIdentity identity)
    {
        var packet = new byte[identity.Kind == PadKind.JoyCon ? 7 : 8];
        (slot >= 129 ? "RPI2"u8 : "RPI1"u8).CopyTo(packet);
        packet[4] = (byte)slot;
        packet[5] = (byte)identity.Generation;
        packet[6] = (byte)identity.Sides;
        if (packet.Length == 8) packet[7] = (byte)identity.Kind;
        return packet;
    }

    internal void SendIdentity(int slot, PadIdentity identity)
    {
        if (slot is not (>= 0 and <= 3 or >= 129 and <= 255))
            return;
        byte[] packet = EncodeIdentity(slot, identity);
        try { client.Send(packet, packet.Length, target); }
        catch (SocketException) { /* NextSync is not listening; the identity is optional. */ }
        catch (ObjectDisposedException) { /* Closing. */ }
    }

    // Explicit release avoids leaking a former guest's gyro and identity on slot reuse.
    internal void Reset(int slot)
    {
        if (slot is not (>= 0 and <= 3 or >= 129 and <= 255)) return;
        byte[] packet = slot >= 129 ? "RPR2\0"u8.ToArray() : "RPR1\0"u8.ToArray();
        packet[4] = (byte)slot;
        try { client.Send(packet, packet.Length, target); }
        catch (SocketException) { /* Local listener unavailable. */ }
        catch (ObjectDisposedException) { /* Closing. */ }
    }

    internal void Send(int slot, MotionSample sample)
    {
        if (slot is not (>= 0 and <= 3 or >= 129 and <= 255))
            return;
        byte[] packet = Encode(slot, sample);
        try { client.Send(packet, packet.Length, target); }
        catch (SocketException) { /* NextSync is not listening; motion is optional. */ }
        catch (ObjectDisposedException) { /* Closing. */ }
    }

    public void Dispose() => client.Dispose();
}
