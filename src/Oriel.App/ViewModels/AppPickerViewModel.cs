// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oriel.Core.Apps;

namespace Oriel.App.ViewModels;

/// <summary>Searchable list of the phone's apps, to add one as a profile or open it once.</summary>
public sealed partial class AppPickerViewModel(MainViewModel main) : ViewModelBase
{
    private IReadOnlyList<PhoneApp> _all = [];
    private CancellationTokenSource? _loading;

    public ObservableCollection<PickerAppViewModel> Visible { get; } = [];

    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial bool ShowSystem { get; set; }
    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string? CountText { get; set; }
    [ObservableProperty] public partial string ManualPackage { get; set; } = "";
    [ObservableProperty] public partial string? ManualError { get; set; }

    partial void OnSearchChanged(string value) => Filter();
    partial void OnShowSystemChanged(bool value) => Filter();

    internal async Task LoadAsync()
    {
        _loading?.Cancel();
        var cts = _loading = new CancellationTokenSource();
        IsLoading = true;
        Error = null;
        try
        {
            _all = await main.ListAppsAsync(cts.Token);
            Filter();
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Error = e.Message;
        }
        finally
        {
            if (_loading == cts) IsLoading = false;
        }
    }

    private void Filter()
    {
        var q = Search.Trim();
        var matches = _all
            .Where(a => ShowSystem || !a.IsSystem)
            .Where(a => q.Length == 0
                || a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                || a.Package.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Visible.Clear();
        foreach (var a in matches) Visible.Add(new PickerAppViewModel(main, a, main.IsAdded(a.Package)));
        CountText = _all.Count == 0 ? null : $"{matches.Count} of {_all.Count} apps";
    }

    [RelayCommand]
    private Task Refresh() => LoadAsync();

    [RelayCommand]
    private void Close()
    {
        _loading?.Cancel();
        main.ClosePanel();
    }

    [RelayCommand]
    private void AddManual()
    {
        var pkg = ManualPackage.Trim();
        if (!PackageName().IsMatch(pkg))
        {
            ManualError = "That doesn't look like a package name (e.g. org.wikipedia).";
            return;
        }
        ManualError = null;
        main.StartNewProfile(null, pkg);
    }

    [GeneratedRegex(@"^[A-Za-z][\w]*(\.[A-Za-z_][\w]*)+$")]
    internal static partial Regex PackageName();
}

public sealed partial class PickerAppViewModel(MainViewModel main, PhoneApp app, bool isAdded) : ViewModelBase
{
    public string Name => app.Name;
    public string Package => app.Package;
    public bool ShowPackage => app.Name != app.Package;
    public bool IsAdded => isAdded;

    public string? Tag => app switch
    {
        { IsSystem: true } => "system",
        { InLauncherList: false, IsDisabled: true } => "asleep",
        { InLauncherList: false } => "no launcher entry",
        _ => null,
    };

    public string? TagHint => app switch
    {
        { InLauncherList: false, IsDisabled: true } =>
            "The phone has put this app to sleep, so scrcpy's app list leaves it out. It still opens.",
        { InLauncherList: false } =>
            "Not in the phone's launcher. It may be a plugin or service with no screen of its own.",
        _ => null,
    };

    [RelayCommand]
    private void Add() => main.StartNewProfile(app.Name == app.Package ? null : app.Name, app.Package);

    [RelayCommand]
    private void OpenOnce() => main.LaunchOnce(app);
}
