// SPDX-License-Identifier: GPL-3.0-or-later
using Avalonia.Threading;

namespace Oriel.App;

/// <summary>
/// One Oriel per Windows session: starting it again brings the running one's window to the front and exits.
/// Two instances would fight over the same phone, adb server, scrcpy sessions and config.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    /// <summary>
    /// Also the installer's AppMutex (installer/oriel.iss), so upgrades and the uninstaller can ask to close Oriel
    /// first: keep the names in sync.
    /// </summary>
    public const string MutexName = "Oriel.Running";

    /// <summary>Set by a second start. Auto-reset: one start, one activation, even if it comes before Listen.</summary>
    private const string ActivateEventName = "Oriel.Activate";

    private Mutex? _mutex;
    private readonly EventWaitHandle? _activate;
    private RegisteredWaitHandle? _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle? activate)
    {
        _mutex = mutex;
        _activate = activate;
    }

    /// <summary>Null when Oriel already runs; it has then been asked to show its window.</summary>
    public static SingleInstance? Acquire()
    {
        var mutex = new Mutex(false, MutexName, out var createdNew);
        // .NET has named events only on Windows. Elsewhere a second start still exits, without raising the first.
        var activate = OperatingSystem.IsWindows()
            ? new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName)
            : null;
        if (createdNew) return new SingleInstance(mutex, activate);

        // This process was just started by the user, so it may hand the foreground to the running one.
        NativeWindows.AllowAnyToSetForeground();
        activate?.Set();
        activate?.Dispose();
        mutex.Dispose();
        return null;
    }

    /// <summary>Runs <paramref name="onActivate"/> on the UI thread each time Oriel is started again.</summary>
    public void Listen(Action onActivate)
    {
        if (_activate is null || _wait is not null) return;
        _wait = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => Dispatcher.UIThread.Post(onActivate),
            null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>
    /// Lets go of the mutex so that an update's installer doesn't take Oriel for running while it closes: run
    /// silently, the installer would give up instead of asking.
    /// </summary>
    public void Release()
    {
        _mutex?.Dispose();
        _mutex = null;
    }

    /// <summary>Takes the mutex again: the installer didn't start, so Oriel stays open.</summary>
    public void Hold() => _mutex ??= new Mutex(false, MutexName);

    public void Dispose()
    {
        _wait?.Unregister(null);
        _activate?.Dispose();
        _mutex?.Dispose();
    }
}
