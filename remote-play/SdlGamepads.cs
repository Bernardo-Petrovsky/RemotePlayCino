using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RemotePlay;

internal static class SdlGamepads
{
    private const string Library = "RemotePlay.SDL3";
    private static readonly Lazy<nint> Native = new(() => NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "SDL3.dll")));
    internal const uint InitGamepad = 0x2000;
    static SdlGamepads() => NativeLibrary.SetDllImportResolver(typeof(SdlGamepads).Assembly,
        (name, _, _) => name == Library ? Native.Value : 0);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void SDL_SetMainReady();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_SetHint([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_InitSubSystem(uint flags);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void SDL_QuitSubSystem(uint flags);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void SDL_Quit();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint SDL_GetError();
    internal static string Error => Marshal.PtrToStringUTF8(SDL_GetError()) ?? "SDL no pudo leer el mando";
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void SDL_SetGamepadEventsEnabled([MarshalAs(UnmanagedType.I1)] bool enabled);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void SDL_SetJoystickEventsEnabled([MarshalAs(UnmanagedType.I1)] bool enabled);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void SDL_UpdateGamepads();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void SDL_LockJoysticks();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void SDL_UnlockJoysticks();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint SDL_GetGamepads(out int count);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SDL_free(nint memory);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint SDL_OpenGamepad(uint id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void SDL_CloseGamepad(nint gamepad);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_GamepadConnected(SafeGamepadHandle gamepad);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint SDL_GetGamepadNameForID(uint id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint SDL_GetGamepadPathForID(uint id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern ushort SDL_GetGamepadVendorForID(uint id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern ushort SDL_GetGamepadProductForID(uint id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int SDL_GetGamepadTypeForID(uint id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int SDL_GetGamepadPlayerIndexForID(uint id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_GetGamepadButton(SafeGamepadHandle gamepad, int button);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern short SDL_GetGamepadAxis(SafeGamepadHandle gamepad, int axis);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_GamepadHasSensor(SafeGamepadHandle gamepad, int type);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_SetGamepadSensorEnabled(SafeGamepadHandle gamepad, int type, [MarshalAs(UnmanagedType.I1)] bool enabled);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_GetGamepadSensorData(SafeGamepadHandle gamepad, int type, [Out] float[] data, int count);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_RumbleGamepad(SafeGamepadHandle gamepad, ushort low, ushort high, uint durationMs);
    internal const int SensorAccel = 1, SensorGyro = 2;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint SDL_GetJoysticks(out int count);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint SDL_GetJoystickNameForID(uint id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern ushort SDL_GetJoystickVendorForID(uint id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern ushort SDL_GetJoystickProductForID(uint id);

    internal readonly record struct JoystickInfo(uint Id, string Name, ushort Vendor, ushort Product);

    // Every joystick SDL sees, including those without a gamepad mapping (diagnostics only).
    internal static JoystickInfo[] GetJoysticks()
    {
        nint array = SDL_GetJoysticks(out int count);
        if (array == 0) throw new IOException(Error);
        try
        {
            if (count is < 0 or > 256) throw new IOException("Lista de dispositivos inválida");
            var list = new JoystickInfo[count];
            for (int i = 0; i < count; i++)
            {
                uint id = unchecked((uint)Marshal.ReadInt32(array, i * sizeof(uint)));
                string name = GuestSession.CleanName(Marshal.PtrToStringUTF8(SDL_GetJoystickNameForID(id)));
                list[i] = new JoystickInfo(id, name[..Math.Min(120, name.Length)], SDL_GetJoystickVendorForID(id), SDL_GetJoystickProductForID(id));
            }
            return list;
        }
        finally { SDL_free(array); }
    }

    internal static string Name(uint id)
    {
        string name = GuestSession.CleanName(Marshal.PtrToStringUTF8(SDL_GetGamepadNameForID(id)));
        return name[..Math.Min(120, name.Length)];
    }
    internal static string DevicePath(uint id) => Marshal.PtrToStringUTF8(SDL_GetGamepadPathForID(id)) ?? $"instance:{id}";
    internal static uint[] GetIds()
    {
        nint array = SDL_GetGamepads(out int count);
        if (array == 0) throw new IOException(Error);
        try
        {
            if (count is < 0 or > 256) throw new IOException("Lista de mandos inválida");
            var ids = new uint[count];
            for (int i = 0; i < count; i++) ids[i] = unchecked((uint)Marshal.ReadInt32(array, i * sizeof(uint)));
            return ids;
        }
        finally { SDL_free(array); }
    }
}

internal sealed class SdlPad(uint id, string key, string name, bool nintendo, int playerIndex, JoyConIdentity? joyCon, bool nextSyncCandidate,
    PadIdentity? kind = null)
    : ControllerDevice(key, name, nintendo, playerIndex)
{
    internal override JoyConIdentity? JoyCon { get; } = joyCon;
    // A Joy-Con names itself by its USB id; a Pro Controller or PlayStation pad by SDL's gamepad type.
    internal override PadIdentity? Identity => JoyCon.HasValue ? base.Identity : kind;
    internal override bool CanUseNextSyncIdentity { get; } = nextSyncCandidate;
    internal override MotionSample? PairMotion => VerticalMotion;
    internal override PadState? PairState
    {
        get
        {
            SdlGamepads.SDL_LockJoysticks();
            try { SdlGamepads.SDL_UpdateGamepads(); return ReadGamepad(); }
            catch (ObjectDisposedException) { return null; }
            finally { SdlGamepads.SDL_UnlockJoysticks(); }
        }
    }
    private readonly SafeGamepadHandle handle = new(SdlGamepads.SDL_OpenGamepad(id));
    internal uint InstanceId { get; } = id;
    internal bool Opened => !handle.IsInvalid;
    private int motionState; // 0 = not checked yet, 1 = sensors enabled, 2 = not available at the last check
    private long motionCheckedAt; // Environment.TickCount64 of the last failed check
    private readonly float[] gyroBuffer = new float[3], accelBuffer = new float[3];

    // A lone Joy-Con sends its motion in the sideways frame its buttons and stick already use.
    internal override MotionSample? Motion
    {
        get
        {
            MotionSample? sample = VerticalMotion;
            return JoyCon is { } half && sample is { } value ? value.ToHorizontal(half.Left) : sample;
        }
    }

    // The sensors as SDL reports them: the controller held upright, as in a Joy-Con pair.
    internal MotionSample? VerticalMotion
    {
        get
        {
            if (handle.IsInvalid) return null;
            // A Joy-Con can report no sensor while SDL is still starting it up, so look again every two seconds
            // instead of giving up on its gyroscope for the whole session.
            if (motionState == 2 && Environment.TickCount64 - motionCheckedAt < 2000) return null;
            try
            {
                SdlGamepads.SDL_LockJoysticks();
                try
                {
                    if (motionState != 1)
                        motionState = SdlGamepads.SDL_GamepadHasSensor(handle, SdlGamepads.SensorGyro)
                            && SdlGamepads.SDL_GamepadHasSensor(handle, SdlGamepads.SensorAccel)
                            && SdlGamepads.SDL_SetGamepadSensorEnabled(handle, SdlGamepads.SensorGyro, true)
                            && SdlGamepads.SDL_SetGamepadSensorEnabled(handle, SdlGamepads.SensorAccel, true) ? 1 : 2;
                    if (motionState != 1)
                    {
                        motionCheckedAt = Environment.TickCount64;
                        return null;
                    }
                    return SdlGamepads.SDL_GetGamepadSensorData(handle, SdlGamepads.SensorGyro, gyroBuffer, 3)
                        && SdlGamepads.SDL_GetGamepadSensorData(handle, SdlGamepads.SensorAccel, accelBuffer, 3)
                        ? MotionSample.FromSdl(gyroBuffer, accelBuffer) : null;
                }
                finally { SdlGamepads.SDL_UnlockJoysticks(); }
            }
            catch (ObjectDisposedException) { return null; }
        }
    }

    internal override void Rumble(byte left, byte right)
    {
        if (handle.IsInvalid) return;
        try
        {
            SdlGamepads.SDL_LockJoysticks();
            try { SdlGamepads.SDL_RumbleGamepad(handle, (ushort)(left * 257), (ushort)(right * 257), RumbleGovernor.MotorLeaseMs); }
            finally { SdlGamepads.SDL_UnlockJoysticks(); }
        }
        catch (ObjectDisposedException) { /* The controller was unplugged. */ }
    }
    internal override PadState? Poll()
    {
        try
        {
            SdlGamepads.SDL_LockJoysticks();
            try
            {
                SdlGamepads.SDL_UpdateGamepads();
                return ReadGamepad(solo: JoyCon.HasValue);
            }
            finally { SdlGamepads.SDL_UnlockJoysticks(); }
        }
        catch (ObjectDisposedException) { return null; }
    }

    internal static PadState? PollPair(SdlPad left, SdlPad right)
    {
        SdlGamepads.SDL_LockJoysticks();
        try
        {
            SdlGamepads.SDL_UpdateGamepads();
            return JoyConPair.Merge(left.ReadGamepad(), right.ReadGamepad());
        }
        catch (ObjectDisposedException) { return null; }
        finally { SdlGamepads.SDL_UnlockJoysticks(); }
    }

    private PadState? ReadGamepad(bool solo = false)
    {
        if (!SdlGamepads.SDL_GamepadConnected(handle)) return null;
        uint buttons = 0;
        for (int i = 0; i < (solo ? 20 : 15); i++)
            if (SdlGamepads.SDL_GetGamepadButton(handle, i)) buttons |= 1u << i;
        PadState pad = Map(buttons, SdlGamepads.SDL_GetGamepadAxis(handle, 0), SdlGamepads.SDL_GetGamepadAxis(handle, 1),
            SdlGamepads.SDL_GetGamepadAxis(handle, 2), SdlGamepads.SDL_GetGamepadAxis(handle, 3),
            SdlGamepads.SDL_GetGamepadAxis(handle, 4), SdlGamepads.SDL_GetGamepadAxis(handle, 5));
        return solo && JoyCon is { } half ? JoyConIdentity.ToHorizontal(half.Left, pad, buttons) : pad;
    }

    // SDL uses button positions and Y-down axes; the existing wire format uses XInput Y-up.
    internal static PadState Map(uint buttons, short lx, short ly, short rx, short ry, short lt, short rt)
    {
        ReadOnlySpan<ushort> bits = [0x1000, 0x2000, 0x4000, 0x8000, 0x20, 0, 0x10, 0x40, 0x80, 0x100, 0x200, 1, 2, 4, 8];
        ushort mapped = 0;
        for (int i = 0; i < bits.Length; i++) if ((buttons & (1u << i)) != 0) mapped |= bits[i];
        return new(mapped, Trigger(lt), Trigger(rt), lx, Invert(ly), rx, Invert(ry));
    }
    private static byte Trigger(short value) => (byte)(Math.Max(0, (int)value) * 255 / short.MaxValue);
    private static short Invert(short value) => value == short.MinValue ? short.MaxValue : (short)-value;
    protected override void Dispose(bool disposing) { if (disposing) handle.Dispose(); }
}

internal sealed class SafeGamepadHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal SafeGamepadHandle(nint pointer) : base(true) => SetHandle(pointer);
    protected override bool ReleaseHandle() { SdlGamepads.SDL_CloseGamepad(handle); return true; }
}
