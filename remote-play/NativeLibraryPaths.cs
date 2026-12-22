using System.Runtime.InteropServices;

// Windows DLLs come only from System32, never from the current folder or PATH, where another program could leave
// a fake one. SDL3 and MsQuic are loaded by their full path.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
