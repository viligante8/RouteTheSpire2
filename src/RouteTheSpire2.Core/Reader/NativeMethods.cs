using System.Runtime.InteropServices;
using System.Text;
using RouteTheSpire2.Core.Geometry;

namespace RouteTheSpire2.Core.Reader;

/// <summary>
/// Win32 P/Invoke: window discovery + raw process-memory reads. Replaces the
/// untapped-node-native <c>getWindowInfo</c> helper and provides the ReadProcessMemory
/// primitive the clean-room Godot reader is built on. None of this is game-version
/// sensitive.
/// </summary>
internal static partial class NativeMethods
{
    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint FindWindow(string? lpClassName, string? lpWindowName);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetWindowRect(nint hWnd, out RECT lpRect);

    [LibraryImport("user32.dll")]
    internal static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    internal static partial uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int GetClassName(nint hWnd, [Out] char[] lpClassName, int nMaxCount);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial nint OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(nint hObject);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool ReadProcessMemory(nint hProcess, nuint lpBaseAddress, void* lpBuffer, nuint nSize, out nuint lpNumberOfBytesRead);

    internal const uint PROCESS_VM_READ = 0x0010;
    internal const uint PROCESS_QUERY_INFORMATION = 0x0400;

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT { public int Left, Top, Right, Bottom; }

    /// <summary>
    /// Port of win32.getWindowInfo(class,title): locate the game window and report
    /// existence, focus, and screen rect. Class/title are matched leniently — either
    /// may be null to match on the other.
    /// </summary>
    internal static WindowInfo GetWindowInfo(string? className, string? title)
    {
        var hwnd = FindWindow(className, title);
        if (hwnd == 0 && title is not null) hwnd = FindWindow(null, title);
        if (hwnd == 0) return new WindowInfo(false, false, default);

        var active = GetForegroundWindow() == hwnd;
        var rect = GetWindowRect(hwnd, out var r)
            ? new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top)
            : default;
        return new WindowInfo(true, active, rect);
    }

    internal static string GetWindowClass(nint hwnd)
    {
        var buf = new char[256];
        var n = GetClassName(hwnd, buf, buf.Length);
        return n > 0 ? new string(buf, 0, n) : "";
    }
}
