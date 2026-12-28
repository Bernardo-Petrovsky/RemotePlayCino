using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using Nefarius.ViGEm.Client.Targets.Xbox360.Exceptions;
using System.Diagnostics;

namespace RemotePlay;

[Flags]
internal enum PadButtons : ushort
{
    None = 0, Up = 0x0001, Down = 0x0002, Left = 0x0004, Right = 0x0008,
    Start = 0x0010, Back = 0x0020, LS = 0x0040, RS = 0x0080, LB = 0x0100, RB = 0x0200,
    A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000
}

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct PadState(
    ushort Buttons, byte LT, byte RT, short LX, short LY, short RX, short RY)
{
    // XInput button bits. Guide and the other reserved bits are excluded.
    internal const ushort ButtonMask = 0xF3FF;
    internal const int PacketSize = 13;

    internal static void Write(Span<byte> buffer, PadState? state)
    {
        buffer[0] = state.HasValue ? (byte)1 : (byte)0;
        PadState pad = state.GetValueOrDefault();
        BinaryPrimitives.WriteUInt16LittleEndian(buffer[1..], pad.Buttons);
        buffer[3] = pad.LT;
        buffer[4] = pad.RT;
        BinaryPrimitives.WriteInt16LittleEndian(buffer[5..], pad.LX);
        BinaryPrimitives.WriteInt16LittleEndian(buffer[7..], pad.LY);
        BinaryPrimitives.WriteInt16LittleEndian(buffer[9..], pad.RX);
        BinaryPrimitives.WriteInt16LittleEndian(buffer[11..], pad.RY);
    }

    internal static PadState? Read(byte[] buffer) => buffer[0] switch
    {
        0 => null,
        1 => new PadState(
            (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(1)) & ButtonMask),
            buffer[3], buffer[4],
            BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(5)),
            BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(7)),
            BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(9)),
            BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(11))),
        _ => throw new IOException("Informe de mando inválido.")
    };
}

internal static class XInput
{
    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        internal uint PacketNumber;
        internal PadState Pad;
    }

    [DllImport("xinput1_4.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint XInputGetState(uint index, out State state);

    internal static PadState? Poll(int index)
    {
        if (index is < 0 or > 3 || XInputGetState((uint)index, out var state) != 0)
            return null;
        return state.Pad with { Buttons = (ushort)(state.Pad.Buttons & PadState.ButtonMask) };
    }
}

internal interface IPadOutput : IDisposable
{
    int BusRoute { get; }
    int Slot { get; }
    event Action<byte, byte>? Vibration;
    void Update(PadState state);
}

internal sealed class VirtualPad : IPadOutput
{
    private static int ownSlots;
    private static readonly Lock OwnGate = new();
    private static readonly HashSet<VirtualPad> Outputs = [];
    private int ownSlot = -1;
    private long nextSlotProbe;
    // The bus address also identifies pads without an XInput slot. The pinned
    // ViGEm client exposes the address only through its internal native binding.
    public int BusRoute { get; }
    private static int ReadBusRoute(IXbox360Controller controller)
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic;
        try
        {
            var handle = controller.GetType().GetProperty("NativeHandle", hidden | System.Reflection.BindingFlags.Instance);
            var index = typeof(ViGEmClient).GetMethod("vigem_target_get_index", hidden | System.Reflection.BindingFlags.Static);
            if (handle?.GetValue(controller) is IntPtr ptr && ptr != IntPtr.Zero &&
                index?.Invoke(null, [ptr]) is uint serial && serial is >= 1 and <= 127)
                return 128 + (int)serial;
        }
        catch (Exception ex) { Trace.Note($"ViGEm: {ex.Message}"); }
        Trace.Note("ViGEm sin identificador de bus. Movimiento limitado a XInput.");
        return -1;
    }
    // Vibration the game or NextSync writes to this pad (large motor, small motor); raised on a ViGEm thread.
    public event Action<byte, byte>? Vibration;
    private void OnFeedback(object sender, Xbox360FeedbackReceivedEventArgs e) => Vibration?.Invoke(e.LargeMotor, e.SmallMotor);

    // XInput slot (0-3) of this pad, or -1 while XInput has not assigned one yet.
    public int Slot
    {
        get
        {
            if (pad is null) return -1;
            int cached = Volatile.Read(ref ownSlot);
            if (cached >= 0) return cached;
            // Guests 5–8 normally never receive an XInput index. Keep forwarding
            // bus motion without throwing a ViGEm exception on every sensor report.
            long now = Stopwatch.GetTimestamp();
            if (now < nextSlotProbe) return -1;
            nextSlotProbe = now + Stopwatch.Frequency / 4;
            try
            {
                int assigned = pad.UserIndex;
                if (assigned is >= 0 and < 4)
                    lock (OwnGate)
                    {
                        if (ownSlot < 0)
                        {
                            ownSlot = assigned;
                            Interlocked.Or(ref ownSlots, 1 << assigned);
                        }
                        return ownSlot;
                    }
            }
            catch (Xbox360UserIndexNotReportedException) { /* XInput assigns the index asynchronously. */ }
            return -1;
        }
    }
    internal static bool IsOwnSlot(int slot)
    {
        if (slot is < 0 or > 3) return false;
        if ((Volatile.Read(ref ownSlots) & (1 << slot)) != 0) return true;
        lock (OwnGate)
        {
            foreach (VirtualPad output in Outputs)
            {
                if (output.pad is null || output.ownSlot >= 0) continue;
                try
                {
                    int assigned = output.pad.UserIndex;
                    if (assigned is >= 0 and < 4)
                    {
                        output.ownSlot = assigned;
                        Interlocked.Or(ref ownSlots, 1 << assigned);
                    }
                }
                catch (Xbox360UserIndexNotReportedException) { /* XInput assigns the index asynchronously. */ }
            }
        }
        return (Volatile.Read(ref ownSlots) & (1 << slot)) != 0;
    }
    private readonly ViGEmClient client = new();
    private readonly IXbox360Controller? pad;

    internal VirtualPad()
    {
        try
        {
            pad = client.CreateXbox360Controller();
            pad.AutoSubmitReport = false;
            pad.FeedbackReceived += OnFeedback;
            pad.Connect();
            BusRoute = ReadBusRoute(pad);
            lock (OwnGate) Outputs.Add(this);
        }
        catch
        {
            try { pad?.Disconnect(); } catch (Exception) { /* Release the bus even after a partial connection. */ }
            client.Dispose();
            throw;
        }
    }

    public void Update(PadState state)
    {
        if (pad is null) return;
        pad.ButtonState = state.Buttons;
        pad.LeftTrigger = state.LT;
        pad.RightTrigger = state.RT;
        pad.LeftThumbX = state.LX;
        pad.LeftThumbY = state.LY;
        pad.RightThumbX = state.RX;
        pad.RightThumbY = state.RY;
        pad.SubmitReport();
    }

    public void Dispose()
    {
        Vibration = null;
        lock (OwnGate)
        {
            try
            {
                try { Update(default); }
                finally { pad?.Disconnect(); }
            }
            finally
            {
                Outputs.Remove(this);
                if (ownSlot is >= 0 and < 4) Interlocked.And(ref ownSlots, ~(1 << ownSlot));
                client.Dispose();
            }
        }
    }
}
