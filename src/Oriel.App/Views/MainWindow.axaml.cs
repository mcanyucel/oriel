// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Bridgewiz.AppUpdate.Avalonia;
using Oriel.App.ViewModels;

namespace Oriel.App.Views;

public partial class MainWindow : Window
{
    private bool _quitConfirmed;
    private MiniPlayerWindow? _miniPlayer;

    public MainWindow() => InitializeComponent();

    private MainViewModel? Vm => DataContext as MainViewModel;

    /// <summary>Oriel was started again: show this window instead (restored if minimized).</summary>
    public void BringToFront()
    {
        Show();
        if (TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != 0 && NativeWindows.Focus(hwnd)) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is not { } vm) return;
        vm.QuitReady += () =>
        {
            _quitConfirmed = true;
            Close();
        };
        vm.PropertyChanged += OnVmPropertyChanged;
        vm.MiniPlayerToggleRequested += ToggleMiniPlayer;
        vm.ShowRequested += BringToFront;
        vm.StartupUpdateCheckRequested += () => _ = UpdateAsync(vm, prompt => prompt.CheckOnStartupAsync(this), onStartup: true);
        vm.UpdateFound += update => _ = UpdateAsync(vm, prompt => prompt.OfferAsync(this, update), onStartup: false);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Vm?.OnOpened();
    }

    /// <summary>
    /// Runs an update flow, and closes Oriel when it has started the installer (which opens Oriel again). Whatever goes
    /// wrong is logged: an update must never keep Oriel from being used.
    /// </summary>
    private async Task UpdateAsync(MainViewModel vm, Func<UpdatePrompt, Task<bool>> flow, bool onStartup)
    {
#if DEBUG
        // Development builds don't keep offering the released version; About > Check now still works.
        if (onStartup) return;
#endif
        var installing = false;
        try
        {
            installing = await flow(new UpdatePrompt(vm.UpdateClient, vm)
            {
                BeforeInstall = async () =>
                {
                    if (!await vm.ConfirmUpdateAsync()) return false;
                    Program.Instance?.Release();
                    return true;
                },
                StartupCheckFailed = e => vm.Log.Info($"Update check failed: {e.Message}"),
            });
        }
        catch (Exception e)
        {
            vm.Log.Info($"Update failed: {e.Message}");
        }

        if (!installing)
        {
            Program.Instance?.Hold();
            return;
        }
        vm.Log.Info("Closing to install an update");
        _quitConfirmed = true;
        Close();
    }

    private void ToggleMiniPlayer()
    {
        if (Vm is not { } vm) return;
        if (_miniPlayer is { } open)
        {
            open.Close();
            return;
        }

        var mini = new MiniPlayerWindow { DataContext = vm.Device };
        mini.PlaceAt(vm.MiniPlayerConfig?.X, vm.MiniPlayerConfig?.Y);
        mini.Closing += (_, _) => vm.SaveMiniPlayerPlacement(mini.Position.X, mini.Position.Y);
        mini.Closed += (_, _) =>
        {
            _miniPlayer = null;
            vm.Device.IsMiniPlayerOpen = false;
        };
        _miniPlayer = mini;
        vm.Device.IsMiniPlayerOpen = true;
        mini.Show();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Keep the log scrolled to the newest line.
        if (e.PropertyName == nameof(MainViewModel.LogText))
            Dispatcher.UIThread.Post(() => LogScroller.ScrollToEnd(), DispatcherPriority.Background);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_quitConfirmed && Vm is { } vm && !vm.ConfirmQuit()) e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _miniPlayer?.Close();
        base.OnClosed(e);
    }

    // Clicking outside closes the app list, but never the editor (it would lose unsaved changes).
    private void OnScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Vm?.Panel is AppPickerViewModel) Vm.ClosePanel();
    }
}
