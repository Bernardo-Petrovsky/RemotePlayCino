namespace RemotePlay;

// Packet sizes and the host reply of the pad stream. Protocol remote-play/8 adds motion to the guest packet and
// the vibration motors to the host reply; older protocols keep their previous sizes.
internal static class PadWire
{
    internal static int ClientPacketSize(bool lowLatency, bool motion) =>
        PadState.PacketSize + (lowLatency ? sizeof(long) : 0) + (motion ? MotionSample.WireSize : 0);

    // The motion block is the sample plus, in its flag byte, the controller identity (see PadIdentity).
    internal static void WriteMotionBlock(Span<byte> destination, MotionSample? sample, PadIdentity? identity)
    {
        MotionSample.Write(destination, sample);
        if (identity is { } value) destination[0] |= value.Encode();
    }

    internal static PadIdentity? ReadIdentity(ReadOnlySpan<byte> motionBlock) => PadIdentity.Decode(motionBlock[0]);

    internal static int HostReplySize(bool motors) => sizeof(long) + 1 + (motors ? 2 : 0);

    internal static void WriteReply(Span<byte> reply, long stamp, GuestDevices devices, byte left, byte right)
    {
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(reply, stamp);
        reply[sizeof(long)] = (byte)devices;
        if (reply.Length >= HostReplySize(true))
        {
            reply[sizeof(long) + 1] = left;
            reply[sizeof(long) + 2] = right;
        }
    }

    internal static (long Stamp, GuestDevices Devices, byte Left, byte Right) ReadReply(ReadOnlySpan<byte> reply)
    {
        long stamp = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(reply);
        var devices = (GuestDevices)reply[sizeof(long)];
        return reply.Length >= HostReplySize(true)
            ? (stamp, devices, reply[sizeof(long) + 1], reply[sizeof(long) + 2])
            : (stamp, devices, (byte)0, (byte)0);
    }
}
