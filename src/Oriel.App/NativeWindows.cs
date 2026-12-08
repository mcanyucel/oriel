// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Oriel.App;

/// <summary>Brings a scrcpy window to the front.</summary>
internal static partial class NativeWindows
{
    private const int SwRestore = 9;

    public static bool Focus(int processId)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var process = Process.GetProcessById(processId);
            var hwnd = process.MainWindowHandle;
            if (hwnd == 0) return false;
            if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
            return SetForegroundWindow(hwnd);
        }
        catch (ArgumentException)
        {
            return false;   // already exited
        }
    }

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
