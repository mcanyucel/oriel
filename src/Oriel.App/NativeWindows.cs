// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Oriel.App;

/// <summary>Brings a scrcpy window, or Oriel's own, to the front.</summary>
internal static partial class NativeWindows
{
    private const int SwRestore = 9;
    private const int AsfwAny = -1;

    public static bool Focus(int processId)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var process = Process.GetProcessById(processId);
            return Focus(process.MainWindowHandle);
        }
        catch (ArgumentException)
        {
            return false;   // already exited
        }
    }

    /// <summary>Restores the window if minimized and brings it to the front.</summary>
    public static bool Focus(nint hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == 0) return false;
        if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
        return SetForegroundWindow(hwnd);
    }

    /// <summary>
    /// Lets another process take the foreground. Windows only lets the process the user just started (or clicked)
    /// do that, so a second Oriel passes it on to the running one.
    /// </summary>
    public static void AllowAnyToSetForeground()
    {
        if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(AsfwAny);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int dwProcessId);

    public static void Open(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hWnd, int nCmdShow);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hWnd);
}
