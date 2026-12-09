// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Oriel.App;

/// <summary>
/// Reports, by process id, clicks into the content of another app's window. Clicks show up as mouse capture:
/// scrcpy's SDL captures the mouse while a button is held. Dragging or resizing a window captures it too, so only
/// captures with the pointer inside the client area count (not the title bar or the borders). Windows coming to
/// the front don't count: switching virtual desktops does that all the time.
/// Windows only; the callback runs on the thread that called <see cref="Start"/>, which must pump messages
/// (the UI thread).
/// </summary>
internal static unsafe partial class WindowClickHook
{
    private const uint EventSystemCaptureStart = 0x0008;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WineventSkipOwnProcess = 0x0002;
    private const int ObjidWindow = 0;

    private static Action<int>? _onClick;

    public static void Start(Action<int> onClick)
    {
        if (!OperatingSystem.IsWindows() || _onClick is not null) return;
        _onClick = onClick;
        SetWinEventHook(EventSystemCaptureStart, EventSystemCaptureStart, 0, &OnEvent, 0, 0,
            WineventOutOfContext | WineventSkipOwnProcess);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnEvent(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        // An exception must never reach the native caller: it would end the process.
        try
        {
            if (hwnd == 0 || idObject != ObjidWindow || !PointerInClientArea(hwnd)) return;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != 0) _onClick?.Invoke((int)pid);
        }
        catch (Exception) { }
    }

    private static bool PointerInClientArea(nint hwnd)
    {
        if (!GetCursorPos(out var cursor) || !GetClientRect(hwnd, out var client)) return false;
        var origin = new Point();
        if (!ClientToScreen(hwnd, ref origin)) return false;
        return cursor.X >= origin.X && cursor.X < origin.X + client.Right
            && cursor.Y >= origin.Y && cursor.Y < origin.Y + client.Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    private static partial nint SetWinEventHook(uint eventMin, uint eventMax, nint hmodWinEventProc,
        delegate* unmanaged[Stdcall]<nint, uint, nint, int, int, uint, uint, void> pfnWinEventProc,
        uint idProcess, uint idThread, uint dwFlags);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out Point lpPoint);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint hWnd, out Rect lpRect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint hWnd, ref Point lpPoint);
}
