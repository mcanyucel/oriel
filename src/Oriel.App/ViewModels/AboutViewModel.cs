// SPDX-License-Identifier: GPL-3.0-or-later
using Bridgewiz.AppUpdate;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Oriel.App.ViewModels;

/// <summary>
/// About: the version, a manual update check and the "check automatically" setting. It opens by itself the first time
/// Oriel runs, to ask about that setting: nothing is checked and nothing is saved until it is closed.
/// </summary>
public sealed partial class AboutViewModel : ViewModelBase
{
    private readonly MainViewModel _main;

    public AboutViewModel(MainViewModel main, bool isFirstRun)
    {
        _main = main;
        IsFirstRun = isFirstRun;
        CheckAutomatically = isFirstRun || main.Config.CheckForUpdates == true;
    }

    public bool IsFirstRun { get; }
    public string Title => IsFirstRun ? "Welcome to Oriel" : "Oriel";
    public string CloseText => IsFirstRun ? "Continue" : "Close";
    public string VersionText { get; } = $"Version {AppInfo.FullVersion.Split('+')[0]}";
    public string FullVersion => AppInfo.FullVersion;
    public string Copyright => AppInfo.Copyright;

    [ObservableProperty] public partial bool CheckAutomatically { get; set; }

    /// <summary>What the last check found, or that one is running.</summary>
    [ObservableProperty] public partial string? Status { get; set; }

    /// <summary>The check failed: say why, and offer the releases page instead.</summary>
    [ObservableProperty] public partial string? Error { get; set; }

    [RelayCommand]
    private async Task CheckNow()
    {
        Error = null;
        Status = "Checking…";
        try
        {
            if (await _main.UpdateClient.CheckAsync(TimeSpan.FromSeconds(15)) is { } update)
            {
                Status = $"Version {update.Version.ToString(3)} is available.";
                _main.OfferUpdate(update);
            }
            else
            {
                Status = "You have the latest version.";
            }
        }
        catch (Exception e)
        {
            Status = null;
            Error = e.Message;
            _main.Log.Info($"Update check failed: {e.Message}");
        }
    }

    [RelayCommand] private void Close() => _main.CloseAbout(this);
    [RelayCommand] private void OpenWebsite() => NativeWindows.Open(AppInfo.Website);
    [RelayCommand] private void OpenReleases() => NativeWindows.Open(AppInfo.Releases);
    [RelayCommand] private void OpenLicense() => NativeWindows.Open(AppInfo.License);
}
