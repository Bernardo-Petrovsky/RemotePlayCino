using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RemotePlay;

internal sealed class SessionPower : IDisposable
{
    private static int active;
    private SafeFileHandle? handle;
    private readonly string role;

    private SessionPower(SafeFileHandle handle, string role)
    {
        this.handle = handle;
        this.role = role;
        Interlocked.Increment(ref active);
        ConnectionLog.Note($"{role} · protección contra suspensión automática activada durante la sesión.");
    }

    internal static int ActiveCount => Volatile.Read(ref active);
    internal SafeFileHandle? RequestHandle => Volatile.Read(ref handle);

    // Power request handles belong to the process, so async continuations can acquire
    // and release them on different threads. No saved power policy is modified.
    internal static SessionPower Acquire(string role)
    {
        var reason = new ReasonContext
        {
            Version = 0,
            Flags = 1,
            SimpleReason = $"{AppBrand.Name}: transmisión de pantalla en curso ({role})."
        };
        SafeFileHandle request = PowerCreateRequest(in reason);
        if (request.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            request.Dispose();
            throw new Win32Exception(error, "Windows no pudo preparar la protección contra suspensión de la sesión.");
        }
        bool system = false;
        try
        {
            if (!PowerSetRequest(request, RequestType.System))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows no pudo mantener el PC despierto durante la sesión.");
            system = true;
            if (!PowerSetRequest(request, RequestType.Display))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows no pudo mantener activa la pantalla durante la sesión.");
            return new SessionPower(request, role);
        }
        catch
        {
            if (system) PowerClearRequest(request, RequestType.System);
            request.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        SafeFileHandle? request = Interlocked.Exchange(ref handle, null);
        if (request is null) return;
        try
        {
            Clear(request, RequestType.Display);
            Clear(request, RequestType.System);
        }
        finally
        {
            request.Dispose();
            Interlocked.Decrement(ref active);
            ConnectionLog.Note($"{role} · protección contra suspensión automática liberada al terminar la sesión.");
        }
    }

    private static void Clear(SafeFileHandle request, RequestType type)
    {
        if (!PowerClearRequest(request, type))
            ConnectionLog.Write("Sesión", "Liberar solicitud de energía",
                new Win32Exception(Marshal.GetLastWin32Error()));
    }

    private enum RequestType { Display = 0, System = 1 }

    // REASON_CONTEXT is 32 bytes on the app's Windows x64 target: the simple string
    // occupies the first pointer of the native union, whose full size is 24 bytes.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Size = 32)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string SimpleReason;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle PowerCreateRequest(in ReasonContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerSetRequest(SafeFileHandle request, RequestType type);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerClearRequest(SafeFileHandle request, RequestType type);
}
