using Avalonia;
using System;

namespace Oriel.App;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    // Held while Oriel runs, so the installer and uninstaller can ask to close it first (AppMutex in
    // installer/oriel.iss: keep the names in sync). Not a single-instance lock.
    public const string RunningMutexName = "Oriel.Running";

    [STAThread]
    public static void Main(string[] args)
    {
        using var running = new Mutex(false, RunningMutexName);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
