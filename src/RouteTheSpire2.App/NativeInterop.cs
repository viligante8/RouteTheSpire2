using System.Runtime.InteropServices;

namespace RouteTheSpire2.App;

/// <summary>Win32 window-style interop for the click-through overlay (port of render.ps1's W32 class).</summary>
internal static partial class NativeInterop
{
    internal const int GWL_EXSTYLE = -20;
    internal const int WS_EX_TRANSPARENT = 0x20;
    internal const int WS_EX_TOOLWINDOW = 0x80;
    internal const int WS_EX_NOACTIVATE = unchecked(0x08000000);

    internal const int SW_HIDE = 0;
    internal const int SW_SHOWNOACTIVATE = 4;
    internal static readonly nint HWND_TOPMOST = -1;
    internal const uint SWP_NOSIZE = 0x1;
    internal const uint SWP_NOMOVE = 0x2;
    internal const uint SWP_NOACTIVATE = 0x10;
    internal const uint SWP_SHOWWINDOW = 0x40;

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")]
    internal static partial int GetWindowLong(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongW")]
    internal static partial int SetWindowLong(nint hWnd, int nIndex, int dwNewLong);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ShowWindow(nint hWnd, int nCmdShow);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [LibraryImport("winmm.dll")]
    internal static partial uint timeBeginPeriod(uint uPeriod);

    [LibraryImport("winmm.dll")]
    internal static partial uint timeEndPeriod(uint uPeriod);
}
