// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Oriel.App;

/// <summary>
/// Reports, by process id, when another app's window comes to the front or is clicked. Clicks show up as mouse
/// capture: scrcpy's SDL captures the mouse while a button is held, so this sees clicks into a window that is
/// already in front too. Windows only; the callback runs on the thread that called <see cref="Start"/>, which
/// must pump messages (the UI thread).
/// </summary>
internal static unsafe partial class WindowActivityHook
{
    private const uint EventSystemForeground = 0x0003;
    private const uint EventSystemCaptureStart = 0x0008;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WineventSkipOwnProcess = 0x0002;
    private const int ObjidWindow = 0;

    private static Action<int>? _onActivity;

    public static void Start(Action<int> onActivity)
    {
        if (!OperatingSystem.IsWindows() || _onActivity is not null) return;
        _onActivity = onActivity;
        const uint flags = WineventOutOfContext | WineventSkipOwnProcess;
        SetWinEventHook(EventSystemForeground, EventSystemForeground, 0, &OnEvent, 0, 0, flags);
        SetWinEventHook(EventSystemCaptureStart, EventSystemCaptureStart, 0, &OnEvent, 0, 0, flags);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnEvent(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        // An exception must never reach the native caller: it would end the process.
        try
        {
            if (hwnd == 0 || idObject != ObjidWindow) return;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != 0) _onActivity?.Invoke((int)pid);
        }
        catch (Exception) { }
    }

    [LibraryImport("user32.dll")]
    private static partial nint SetWinEventHook(uint eventMin, uint eventMax, nint hmodWinEventProc,
        delegate* unmanaged[Stdcall]<nint, uint, nint, int, int, uint, uint, void> pfnWinEventProc,
        uint idProcess, uint idThread, uint dwFlags);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
}
