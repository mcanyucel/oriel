// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using Avalonia.Threading;
using Bridgewiz.AppUpdate;
using Bridgewiz.AppUpdate.Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oriel.Core;
using Oriel.Core.Adb;
using Oriel.Core.Apps;
using Oriel.Core.Config;
using Oriel.Core.Phone;
using Oriel.Core.Sessions;

namespace Oriel.App.ViewModels;

public sealed partial class MainViewModel : ViewModelBase, IUpdateSettings, IDisposable
{
    private const int MaxLogLines = 300;
    private static readonly OrielConfig EmptyConfig = new();

    private readonly ConfigStore? _store;
    // Set once scrcpy and adb are found: at startup, or later by "Check again".
    private ToolPaths? _tools;
    private AdbClient? _adb;
    private PhoneConnector? _connector;
    private ConnectionMonitor? _monitor;
    private SessionManager? _sessions;
    private readonly DispatcherTimer _clock;
    private readonly Queue<string> _logLines = new();

    public MainViewModel(string[] args)
    {
        Log = new OrielLog(OrielLog.DefaultDirectory);
        Log.Written += e => Ui(() => AppendLog(e));
        Device = new DeviceViewModel(this);

        try
        {
            _store = ConfigStore.Open(ConfigArgument(args));
            ConfigPath = _store.FilePath;
            if (_store.ImportedFrom is { } from)
                Log.Info($"Copied the scripts' config from {from} to {_store.FilePath}. The scripts use this copy from now on.");
        }
        catch (Exception e)
        {
            StartupError = $"Could not read {ConfigStore.DefaultPath}:\n{e.Message}";
            Log.Info($"ERROR: {StartupError}");
        }

        if (_store is not null) StartTools();

        RebuildProfiles();
        RefreshDevice();
        Device.MiniPlayerOnTop = Config.MiniPlayer?.EffectiveAlwaysOnTop ?? true;
        _clock = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            foreach (var s in Sessions) s.Refresh();
            Device.Tick();
        });
        _clock.Start();
    }

    public OrielLog Log { get; }
    public DeviceViewModel Device { get; }
    public ObservableCollection<ProfileItemViewModel> Profiles { get; } = [];
    public ObservableCollection<SessionItemViewModel> Sessions { get; } = [];

    public string ConfigPath { get; } = ConfigStore.DefaultPath;

    [ObservableProperty] public partial string? StartupError { get; set; }
    /// <summary>scrcpy or adb is missing: offer "Check again" (e.g. after installing scrcpy with winget).</summary>
    [ObservableProperty] public partial bool CanRetryTools { get; set; }
    [ObservableProperty] public partial string? Notice { get; set; }
    [ObservableProperty] public partial string ToolsText { get; set; } = "";

    public string FullVersion => AppInfo.FullVersion;

    /// <summary>"Oriel 0.1.2", for the footer.</summary>
    public string VersionText => $"Oriel {FullVersion.Split('+')[0]}";
    [ObservableProperty] public partial string LogText { get; set; } = "";
    [ObservableProperty] public partial bool HasProfiles { get; set; }
    [ObservableProperty] public partial bool HasSessions { get; set; }
    [ObservableProperty] public partial bool IsQuitConfirmVisible { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPanel))]
    public partial ViewModelBase? Panel { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAbout))]
    public partial AboutViewModel? About { get; set; }

    public bool HasAbout => About is not null;
    public bool HasPanel => Panel is not null;
    public bool CanUsePhone => _sessions is not null;

    internal PhoneConnector? Connector => _connector;
    public bool HasActiveSessions => _sessions?.HasActiveSessions ?? false;

    /// <summary>Raised once the window may really close (after the quit confirmation).</summary>
    public event Action? QuitReady;

    /// <summary>The window opens or closes the mini player (a view's job, not the view model's).</summary>
    public event Action? MiniPlayerToggleRequested;

    /// <summary>"Open Oriel" from the mini player: the main window comes forward.</summary>
    public event Action? ShowRequested;

    internal OrielConfig Config => _store?.Config ?? EmptyConfig;
    internal ConnectionMonitor? Monitor => _monitor;

    // ------------------------------------------------------------ tools

    private void StartTools()
    {
        try
        {
            _tools = ToolLocator.Locate(Config);
        }
        catch (ToolNotFoundException e)
        {
            StartupError = e.Message;
            CanRetryTools = true;
            Log.Info($"ERROR: {e.Message}");
            return;
        }

        StartupError = null;
        CanRetryTools = false;
        _adb = new AdbClient(new AdbProcessRunner(_tools.Adb));
        _connector = new PhoneConnector(_adb, Log);
        _monitor = new ConnectionMonitor(() => Config, _connector, _adb, Log);
        _monitor.Changed += () => Ui(RefreshDevice);
        _sessions = new SessionManager(() => Config, _tools, _connector, _adb, Log);
        _sessions.SessionAdded += s => Ui(() => OnSessionAdded(s));
        _sessions.SessionChanged += s => Ui(() => OnSessionChanged(s));
        _sessions.SessionRemoved += s => Ui(() => OnSessionRemoved(s));
        ToolsText = $"adb {_tools.Adb}";
        _ = CheckScrcpyAsync(_tools.Scrcpy);
        _monitor.Start();
        OnPropertyChanged(nameof(CanUsePhone));
    }

    /// <summary>"Check again" after installing scrcpy: no restart needed (the locator reads the current PATH).</summary>
    [RelayCommand]
    private void RetryTools()
    {
        StartTools();
        if (_tools is null) return;
        Log.Info($"Found scrcpy at {_tools.Scrcpy}");
        RefreshDevice();
    }

    // ------------------------------------------------------------ apps

    [RelayCommand]
    private void AddApp()
    {
        var picker = new AppPickerViewModel(this);
        Panel = picker;
        _ = picker.LoadAsync();
    }

    internal void EditProfile(AppProfile profile) =>
        Panel = new ProfileEditorViewModel(this, profile, isNew: false);

    internal void StartNewProfile(string? name, string package)
    {
        var profile = new AppProfile { Id = Config.NewAppId(name ?? package.Split('.').Last()), Name = name, Package = package };
        Panel = new ProfileEditorViewModel(this, profile, isNew: true);
    }

    [RelayCommand]
    internal void ClosePanel() => Panel = null;

    internal bool IsAdded(string package) =>
        Config.Apps.Any(a => string.Equals(a.Package, package, StringComparison.Ordinal));

    internal bool SaveProfile(AppProfile profile, bool isNew)
    {
        if (_store is null) return false;
        if (isNew) Config.Apps.Add(profile);
        if (!TrySaveConfig()) return false;
        RebuildProfiles();
        Panel = null;
        return true;
    }

    internal void DeleteProfile(AppProfile profile)
    {
        Config.Apps.Remove(profile);
        TrySaveConfig();
        RebuildProfiles();
        Panel = null;
    }

    internal async Task<IReadOnlyList<PhoneApp>> ListAppsAsync(CancellationToken ct)
    {
        if (_tools is null || _adb is null || _connector is null) throw new InvalidOperationException(StartupError ?? "Not ready");
        var serial = _monitor?.Connection?.Serial ?? (await _connector.ConnectAsync(Config.Device, ct)).Serial;
        return await new AppCatalog(_tools, _adb).ListAsync(serial, ct);
    }

    internal void LaunchOrFocus(AppProfile profile)
    {
        if (_sessions is null) return;
        if (_sessions.FindActive(profile.Id) is { } running)
        {
            Focus(running);
            return;
        }
        // A new attempt replaces an earlier failure of the same app.
        foreach (var failed in _sessions.Sessions.Where(s => !s.IsActive && s.Profile.Id == profile.Id).ToList())
            _sessions.Dismiss(failed);
        _sessions.Launch(profile);
    }

    /// <summary>One-off launch without a profile, with the config's defaults (like launch.ps1 -Package).</summary>
    internal void LaunchOnce(PhoneApp app) =>
        LaunchOrFocus(new AppProfile { Id = app.Package, Name = app.Name == app.Package ? null : app.Name, Package = app.Package });

    private void RebuildProfiles()
    {
        Profiles.Clear();
        foreach (var app in Config.Apps)
        {
            Profiles.Add(new ProfileItemViewModel(this, app, EffectiveSettings.Resolve(app, Config.Defaults))
            {
                IsRunning = _sessions?.FindActive(app.Id) is not null,
            });
        }
        HasProfiles = Profiles.Count > 0;
    }

    // ------------------------------------------------------------ sessions

    internal void Focus(ScrcpySession session)
    {
        if (session.ProcessId is { } pid) NativeWindows.Focus(pid);
    }

    internal Task StopAsync(ScrcpySession session) => _sessions?.StopAsync(session) ?? Task.CompletedTask;

    internal void Dismiss(ScrcpySession session) => _sessions?.Dismiss(session);

    private void OnSessionAdded(ScrcpySession s)
    {
        if (Sessions.Any(x => x.Session == s)) return;
        Sessions.Add(new SessionItemViewModel(this, s));
        HasSessions = true;
        UpdateRunningFlags();
    }

    private void OnSessionChanged(ScrcpySession s)
    {
        var item = Sessions.FirstOrDefault(x => x.Session == s);
        var wasRunning = item?.IsRunning ?? false;
        item?.Refresh();
        UpdateRunningFlags();
        // The session just woke the phone: refresh the phone bar now rather than at the next poll.
        if (s.State == SessionState.Running && !wasRunning) _monitor?.Kick(manual: false);
        RefreshDevice();
    }

    private void OnSessionRemoved(ScrcpySession s)
    {
        if (Sessions.FirstOrDefault(x => x.Session == s) is { } item) Sessions.Remove(item);
        HasSessions = Sessions.Count > 0;
        UpdateRunningFlags();
        RefreshDevice();
    }

    private void UpdateRunningFlags()
    {
        foreach (var p in Profiles) p.IsRunning = _sessions?.FindActive(p.Profile.Id) is not null;
    }

    // ------------------------------------------------------------ waking the phone

    private static readonly TimeSpan WindowWakeInterval = TimeSpan.FromSeconds(2);
    private DateTimeOffset _lastWindowWake;
    private bool _waking;

    /// <summary>"Wake phone": keeps the phone's screen dark if any open window was launched with "turn screen off".</summary>
    internal Task WakePhoneAsync() =>
        WakeAsync(_sessions?.Sessions.Any(s => s.IsActive && TurnsScreenOff(s)) ?? false);

    /// <summary>
    /// Another app's window was clicked (<see cref="WindowClickHook"/>). If it is an app
    /// window and the phone fell asleep (black window), wake it: scrcpy's own MOD+p no longer does (scrcpy 5).
    /// Waking only lasts a few seconds unless the window is used, as on the lock screen.
    /// </summary>
    internal void OnWindowClicked(int processId)
    {
        if (_sessions?.Sessions.FirstOrDefault(s => s.State == SessionState.Running && s.ProcessId == processId)
            is not { } session) return;
        // Each click checks the phone over adb: at most one check per interval.
        if (DateTimeOffset.Now - _lastWindowWake < WindowWakeInterval) return;
        _lastWindowWake = DateTimeOffset.Now;
        _ = WakeAsync(TurnsScreenOff(session));
    }

    private bool TurnsScreenOff(ScrcpySession s) => EffectiveSettings.Resolve(s.Profile, Config.Defaults).TurnScreenOff;

    private async Task WakeAsync(bool keepPanelOff)
    {
        if (_monitor is null || _waking) return;
        _waking = true;
        try
        {
            await _monitor.WakeAsync(keepPanelOff);
        }
        catch (Exception e)
        {
            Log.Info($"Could not wake the phone: {e.Message}");
        }
        finally
        {
            _waking = false;
        }
    }

    // ------------------------------------------------------------ phone

    private void RefreshDevice() => Device.Update(_monitor, Config, HasActiveSessions);

    /// <summary>Opens the pairing panel (first run, or a phone that lost its pairing).</summary>
    internal void SetUpPhone()
    {
        if (_connector is not null) Panel = new PairPhoneViewModel(this, _connector, Config.Device.Ip);
    }

    /// <summary>Saves a phone found by pairing or detection, and connects to it.</summary>
    internal void UseNewPhone(DeviceConfig found)
    {
        var device = Config.Device;
        var samePhone = string.Equals(device.Serial, found.Serial, StringComparison.OrdinalIgnoreCase);
        device.Serial = found.Serial;
        device.Ip = found.Ip;
        if (!samePhone || string.IsNullOrWhiteSpace(device.Name)) device.Name = found.Name;
        device.Port ??= found.Port;
        device.AutoTcpip ??= found.AutoTcpip;
        if (TrySaveConfig()) Log.Info($"Saved {found.Name} ({found.Serial}) as the phone");
        Panel = null;
        _monitor?.Kick();
        RefreshDevice();
    }

    internal void SaveDeviceIp(string ip)
    {
        Config.Device.Ip = ip;
        if (TrySaveConfig()) Log.Info($"Saved phone IP {ip}");
        RefreshDevice();
    }

    // ------------------------------------------------------------ mini player

    internal void ToggleMiniPlayer() => MiniPlayerToggleRequested?.Invoke();

    internal MiniPlayerConfig? MiniPlayerConfig => Config.MiniPlayer;

    internal void ShowMainWindow() => ShowRequested?.Invoke();

    internal void SaveMiniPlayerPlacement(int x, int y)
    {
        if (_store is null || Config.MiniPlayer is { X: var ox, Y: var oy } && ox == x && oy == y) return;
        Config.MiniPlayer ??= new MiniPlayerConfig();
        Config.MiniPlayer.X = x;
        Config.MiniPlayer.Y = y;
        TrySaveConfig();
    }

    internal void SaveMiniPlayerOnTop(bool onTop)
    {
        if (_store is null || (Config.MiniPlayer?.EffectiveAlwaysOnTop ?? true) == onTop) return;
        Config.MiniPlayer ??= new MiniPlayerConfig();
        Config.MiniPlayer.AlwaysOnTop = onTop;
        TrySaveConfig();
    }

    // ------------------------------------------------------------ updates and About

    private UpdateClient? _updateClient;
    private TaskCompletionSource<bool>? _updateQuit;

    internal UpdateClient UpdateClient => _updateClient ??= CreateUpdateClient();

    private UpdateClient CreateUpdateClient()
    {
        var options = AppInfo.UpdateOptions(Config.UpdateServer);
        return new UpdateClient(UpdateClient.CreateHttpClient(options), options);
    }

    /// <summary>The user hasn't been asked about update checks yet (first run, or upgraded from a version without them).</summary>
    private bool IsUpdateChoiceMissing => _store is not null && Config.CheckForUpdates is null;

    /// <summary>The window runs the startup check: it owns the dialog that offers an update.</summary>
    public event Action? StartupUpdateCheckRequested;

    /// <summary>The user's own check found a newer version: the window offers it.</summary>
    public event Action<UpdateInfo>? UpdateFound;

    bool IUpdateSettings.CheckOnStartup => Config.CheckForUpdates == true;

    string? IUpdateSettings.SkippedVersion
    {
        get => Config.SkippedVersion;
        set => Config.SkippedVersion = value;
    }

    void IUpdateSettings.Save() => TrySaveConfig();

    /// <summary>The window has opened: ask about update checks if that's still open, otherwise look for an update.</summary>
    public void OnOpened()
    {
        if (IsUpdateChoiceMissing) About = new AboutViewModel(this, isFirstRun: true);
        else StartupUpdateCheckRequested?.Invoke();
    }

    [RelayCommand]
    private void ShowAbout() => About = new AboutViewModel(this, isFirstRun: false);

    internal void CloseAbout(AboutViewModel about)
    {
        About = null;
        if (_store is not null && Config.CheckForUpdates != about.CheckAutomatically)
        {
            Config.CheckForUpdates = about.CheckAutomatically;
            TrySaveConfig();
        }
        if (about.IsFirstRun) StartupUpdateCheckRequested?.Invoke();
    }

    internal void OfferUpdate(UpdateInfo update)
    {
        // Closed while the check ran: the user moved on.
        if (About is not { } about) return;
        CloseAbout(about);
        UpdateFound?.Invoke(update);
    }

    /// <summary>
    /// Before an update installs: closes the app windows if the user agrees (the same question as when quitting).
    /// False: they keep Oriel open, and the update waits.
    /// </summary>
    public async Task<bool> ConfirmUpdateAsync()
    {
        if (!HasActiveSessions) return true;
        _updateQuit = new TaskCompletionSource<bool>();
        IsQuitConfirmVisible = true;
        try
        {
            return await _updateQuit.Task;
        }
        finally
        {
            _updateQuit = null;
        }
    }

    // ------------------------------------------------------------ misc

    [RelayCommand]
    private void OpenLogFolder() => NativeWindows.Open(Log.LogDirectory);

    [RelayCommand]
    private void OpenConfigFolder() => NativeWindows.Open(Path.GetDirectoryName(ConfigPath)!);

    [RelayCommand]
    private void DismissNotice() => Notice = null;

    /// <summary>Called by the window when it is asked to close.</summary>
    public bool ConfirmQuit()
    {
        if (!HasActiveSessions) return true;
        IsQuitConfirmVisible = true;
        return false;
    }

    [RelayCommand]
    private async Task QuitAndCloseWindows()
    {
        IsQuitConfirmVisible = false;
        if (_sessions is not null) await _sessions.StopAllAsync();
        if (_updateQuit is { } update) update.TrySetResult(true);
        else QuitReady?.Invoke();
    }

    [RelayCommand]
    private void CancelQuit()
    {
        IsQuitConfirmVisible = false;
        _updateQuit?.TrySetResult(false);
    }

    public void Dispose()
    {
        _clock.Stop();
        _monitor?.Dispose();
    }

    private bool TrySaveConfig()
    {
        try
        {
            _store?.Save();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice = $"Could not save {ConfigPath}: {e.Message}";
            return false;
        }
    }

    private async Task CheckScrcpyAsync(string scrcpy)
    {
        var version = await ToolLocator.GetScrcpyVersionAsync(scrcpy);
        Ui(() =>
        {
            ToolsText = $"scrcpy {version?.ToString() ?? "(unknown version)"} · {ToolsText}";
            if (version is not null && version < ToolLocator.MinimumScrcpy)
                Notice = $"scrcpy {version} is too old: Oriel needs {ToolLocator.MinimumScrcpy} or newer for --new-display and --start-app.";
        });
    }

    private void AppendLog(LogEntry e)
    {
        foreach (var line in e.Message.Split('\n'))
            _logLines.Enqueue($"{e.Time:HH:mm:ss}  {line.TrimEnd()}");
        while (_logLines.Count > MaxLogLines) _logLines.Dequeue();
        LogText = string.Join('\n', _logLines);
    }

    private static string? ConfigArgument(string[] args)
    {
        var i = Array.IndexOf(args, "--config");
        return i >= 0 && i + 1 < args.Length ? Path.GetFullPath(args[i + 1]) : null;
    }

    internal static void Ui(Action action) => Dispatcher.UIThread.Post(action);
}
