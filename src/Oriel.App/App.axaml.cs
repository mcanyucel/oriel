// SPDX-License-Identifier: GPL-3.0-or-later
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Oriel.App.ViewModels;
using Oriel.App.Views;

namespace Oriel.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel(desktop.Args ?? []);
            var window = new MainWindow { DataContext = vm };
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => vm.Dispose();
            Program.Instance?.Listen(window.BringToFront);
            WindowClickHook.Start(vm.OnWindowClicked);   // clicking into a black app window wakes the phone
        }

        base.OnFrameworkInitializationCompleted();
    }
}
