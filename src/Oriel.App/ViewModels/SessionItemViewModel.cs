// SPDX-License-Identifier: GPL-3.0-or-later
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oriel.Core.Sessions;

namespace Oriel.App.ViewModels;

public sealed partial class SessionItemViewModel : ViewModelBase
{
    private readonly MainViewModel _main;

    public SessionItemViewModel(MainViewModel main, ScrcpySession session)
    {
        _main = main;
        Session = session;
        Refresh();
    }

    public ScrcpySession Session { get; }
    public string Name => Session.Profile.DisplayName;

    [ObservableProperty] public partial string StateText { get; set; } = "";
    [ObservableProperty] public partial string? Detail { get; set; }
    [ObservableProperty] public partial string? ErrorText { get; set; }
    [ObservableProperty] public partial bool IsRunning { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; }
    [ObservableProperty] public partial bool IsFailed { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }

    public void Refresh()
    {
        var s = Session;
        IsRunning = s.State == SessionState.Running;
        IsActive = s.IsActive;
        IsFailed = s.State == SessionState.Failed;
        IsBusy = s.State is SessionState.Connecting or SessionState.Reconnecting;
        StateText = s.State switch
        {
            SessionState.Connecting => "Connecting",
            SessionState.Running => "Open",
            SessionState.Reconnecting => "Reconnecting",
            SessionState.Failed => "Failed",
            _ => "Closed",
        };
        Detail = s.State switch
        {
            SessionState.Running when s.RunningSince is { } since =>
                Uptime(DateTimeOffset.Now - since) + (s.Fps is { } fps ? $" · {fps} fps" : ""),
            SessionState.Failed => null,
            _ => s.Message,
        };
        ErrorText = IsFailed ? s.Message : null;
    }

    private static string Uptime(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : t.ToString(@"m\:ss");

    [RelayCommand]
    private void Focus() => _main.Focus(Session);

    [RelayCommand]
    private Task Close() => _main.StopAsync(Session);

    [RelayCommand]
    private void OpenLog() => NativeWindows.Open(Session.LogFile);

    [RelayCommand]
    private void Retry() => _main.LaunchOrFocus(Session.Profile);

    [RelayCommand]
    private void Dismiss() => _main.Dismiss(Session);
}
