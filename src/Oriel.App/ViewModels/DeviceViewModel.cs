// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oriel.Core.Config;
using Oriel.Core.Phone;

namespace Oriel.App.ViewModels;

/// <summary>One thermal sensor in the temperature box; warm readings are tinted.</summary>
public sealed record SensorItem(string Label, string RawName, string Value, GaugeLevel Level)
{
    public bool IsWarn => Level == GaugeLevel.Warn;
    public bool IsBad => Level == GaugeLevel.Bad;
}

/// <summary>The phone bar: connection, health, now playing, wake, IP hint. The mini player shows the same now playing.</summary>
public sealed partial class DeviceViewModel(MainViewModel main) : ViewModelBase
{
    private string? _currentIp;

    [ObservableProperty] public partial string Title { get; set; } = "Phone";
    [ObservableProperty] public partial string StatusText { get; set; } = "";
    [ObservableProperty] public partial bool IsConnected { get; set; }
    [ObservableProperty] public partial bool IsConnecting { get; set; }
    [ObservableProperty] public partial bool IsOffline { get; set; }
    [ObservableProperty] public partial bool IsNotConfigured { get; set; }
    [ObservableProperty] public partial bool IsAvailable { get; set; }
    [ObservableProperty] public partial string? ConnectionText { get; set; }
    [ObservableProperty] public partial string? ErrorText { get; set; }

    [ObservableProperty] public partial bool HasHealth { get; set; }
    [ObservableProperty] public partial string? ThrottleText { get; set; }
    [ObservableProperty] public partial bool ThrottleOk { get; set; }
    [ObservableProperty] public partial bool ThrottleWarn { get; set; }
    [ObservableProperty] public partial bool ThrottleBad { get; set; }
    [ObservableProperty] public partial bool IsAsleep { get; set; }

    // Temperature box: thermometer colored by the hottest sensor.
    [ObservableProperty] public partial bool HasTemps { get; set; }
    [ObservableProperty] public partial string? MaxTempText { get; set; }
    [ObservableProperty] public partial string? HottestText { get; set; }
    [ObservableProperty] public partial bool TempOk { get; set; }
    [ObservableProperty] public partial bool TempWarn { get; set; }
    [ObservableProperty] public partial bool TempBad { get; set; }
    [ObservableProperty] public partial double ThermometerFill { get; set; }
    [ObservableProperty] public partial IReadOnlyList<SensorItem> Sensors { get; set; } = [];

    // Battery box.
    [ObservableProperty] public partial bool HasBattery { get; set; }
    [ObservableProperty] public partial string? BatteryPercentText { get; set; }
    [ObservableProperty] public partial string? ChargingText { get; set; }
    [ObservableProperty] public partial string? BatteryDetail { get; set; }
    [ObservableProperty] public partial bool IsCharging { get; set; }
    [ObservableProperty] public partial bool BatteryOk { get; set; }
    [ObservableProperty] public partial bool BatteryWarn { get; set; }
    [ObservableProperty] public partial bool BatteryBad { get; set; }
    [ObservableProperty] public partial double BatteryFill { get; set; }

    // Sizes of the drawn gauges in MainWindow.axaml, in pixels. The thermometer's column starts at the bulb's
    // center, so its first 8 px are hidden behind the bulb's fill; the rest of the tube is 30 px.
    private const double ThermometerHidden = 8;
    private const double ThermometerTube = 30;
    private const double BatteryInner = 40;   // 48 wide - 2 x 1.5 border - 2 x 2.5 padding

    [ObservableProperty] public partial string? IpHint { get; set; }

    // Now playing: the tile in the phone bar and the mini player window.
    private NowPlaying? _nowPlaying;
    private byte[]? _artBytes;
    [ObservableProperty] public partial bool HasMedia { get; set; }
    [ObservableProperty] public partial string MediaTitle { get; set; } = "Nothing playing";
    [ObservableProperty] public partial string? MediaSubtitle { get; set; }
    /// <summary>"artist · album · app": the phone bar strip's second line (the app is trimmed first).</summary>
    [ObservableProperty] public partial string? MediaDetailLine { get; set; }
    [ObservableProperty] public partial string? MediaTooltip { get; set; }
    /// <summary>The strip's text spans the progress bar's column when there is no bar.</summary>
    [ObservableProperty] public partial int MediaTextSpan { get; set; } = 2;
    [ObservableProperty] public partial string? MediaApp { get; set; }
    [ObservableProperty] public partial string? MediaTime { get; set; }
    [ObservableProperty] public partial double MediaProgress { get; set; }
    [ObservableProperty] public partial bool HasDuration { get; set; }
    [ObservableProperty] public partial bool IsMediaPlaying { get; set; }
    [ObservableProperty] public partial bool CanPlayPause { get; set; }
    [ObservableProperty] public partial bool CanSkipNext { get; set; }
    [ObservableProperty] public partial bool CanSkipPrevious { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasArt))]
    public partial Bitmap? MediaArt { get; set; }
    public bool HasArt => MediaArt is not null;
    /// <summary>Connected and the helper isn't on the phone: offer to install it.</summary>
    [ObservableProperty] public partial bool CanInstallMediaHelper { get; set; }
    [ObservableProperty] public partial bool IsMediaHelperInstalled { get; set; }
    [ObservableProperty] public partial bool IsMediaHelperBusy { get; set; }
    [ObservableProperty] public partial bool IsMiniPlayerOpen { get; set; }
    [ObservableProperty] public partial bool MiniPlayerOnTop { get; set; } = true;

    partial void OnMiniPlayerOnTopChanged(bool value) => main.SaveMiniPlayerOnTop(value);

    internal void Update(ConnectionMonitor? monitor, OrielConfig config, bool windowsOpen)
    {
        var device = config.Device;
        var state = monitor?.State;
        Title = !string.IsNullOrWhiteSpace(device.Name) ? device.Name : monitor?.Model ?? "Phone";
        IsAvailable = monitor is not null;
        IsConnected = state == PhoneState.Connected;
        IsConnecting = state == PhoneState.Connecting;
        IsOffline = state == PhoneState.Disconnected;
        IsNotConfigured = state == PhoneState.NotConfigured;

        StatusText = state switch
        {
            PhoneState.Connected => "Connected",
            PhoneState.Connecting => "Connecting…",
            PhoneState.Disconnected => "Not connected",
            PhoneState.NotConfigured => "Not set up",
            _ => "Unavailable",
        };

        var c = IsConnected ? monitor!.Connection : null;
        ConnectionText = c is null ? null : $"{c.Serial} · {KindText(c.Kind)}";
        ErrorText = state switch
        {
            PhoneState.Disconnected => (monitor!.LastError ?? "Not connected.") + "\n\nRetrying every 15 s.",
            PhoneState.NotConfigured =>
                "Click Set up phone to pair your phone with this PC over Wi-Fi. It takes a minute, once per PC.",
            _ => null,
        };

        _currentIp = c?.PhoneIp;
        IpHint = c?.PhoneIp is { } ip && ip != device.Ip?.Trim()
            ? $"The phone is now at {ip}, but the config says {(string.IsNullOrWhiteSpace(device.Ip) ? "nothing" : device.Ip)}. " +
              "Saving it makes reconnecting faster (a DHCP reservation on the router keeps it fixed)."
            : null;

        UpdateHealth(IsConnected ? monitor!.Health : null, windowsOpen);
        UpdateMedia(IsConnected ? monitor!.NowPlaying : null, config);
        CanInstallMediaHelper = IsConnected && monitor!.MediaHelperState == MediaHelperState.NotInstalled;
        IsMediaHelperInstalled = IsConnected && monitor!.MediaHelperState == MediaHelperState.Installed;
    }

    private void UpdateMedia(NowPlaying? now, OrielConfig config)
    {
        _nowPlaying = now;
        HasMedia = now is not null;
        IsMediaPlaying = now?.Session.IsPlaying ?? false;
        CanPlayPause = now?.Session.CanPlayPause ?? false;
        CanSkipNext = now?.Session.CanSkipNext ?? false;
        CanSkipPrevious = now?.Session.CanSkipPrevious ?? false;
        MediaTitle = now?.Title ?? "Nothing playing";
        MediaSubtitle = now is null ? null : string.Join(" · ", new[] { now.Artist, now.Album }.Where(s => !string.IsNullOrEmpty(s)));
        MediaApp = now is null ? null : AppName(now.Session.Package, config);
        MediaDetailLine = string.Join(" · ", new[] { MediaSubtitle, MediaApp }.Where(s => !string.IsNullOrEmpty(s)));
        MediaTooltip = now is null ? null : string.Join("\n", new[] { MediaTitle, MediaSubtitle, MediaApp }.Where(s => !string.IsNullOrEmpty(s)));
        HasDuration = now?.Duration is { TotalMilliseconds: > 0 };
        MediaTextSpan = HasDuration ? 1 : 2;

        var art = now?.Art;
        if (!ReferenceEquals(art, _artBytes))
        {
            _artBytes = art;
            var old = MediaArt;
            MediaArt = art is null ? null : LoadBitmap(art);
            old?.Dispose();
        }
        Tick();
    }

    /// <summary>Every second: the playback position moves on between polls.</summary>
    internal void Tick()
    {
        if (_nowPlaying is not { } now)
        {
            MediaTime = null;
            MediaProgress = 0;
            return;
        }
        var position = now.PositionAt(DateTimeOffset.Now);
        if (now.Duration is { TotalMilliseconds: > 0 } duration)
        {
            if (position > duration) position = duration;
            MediaTime = $"{Clock(position)} / {Clock(duration)}";
            MediaProgress = position / duration;
        }
        else
        {
            MediaTime = Clock(position);
            MediaProgress = 0;
        }
    }

    private static string Clock(TimeSpan t) =>
        t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);

    private static Bitmap? LoadBitmap(byte[] jpeg)
    {
        try
        {
            using var stream = new MemoryStream(jpeg);
            return new Bitmap(stream);
        }
        catch (Exception)
        {
            return null;   // a cover Avalonia can't decode: show the note instead
        }
    }

    private static readonly Dictionary<string, string> KnownPlayers = new(StringComparer.Ordinal)
    {
        ["com.apple.android.music"] = "Apple Music",
        ["com.google.android.apps.youtube.music"] = "YouTube Music",
        ["com.google.android.youtube"] = "YouTube",
        ["com.spotify.music"] = "Spotify",
        ["com.sec.android.app.music"] = "Samsung Music",
        ["deezer.android.app"] = "Deezer",
        ["com.amazon.mp3"] = "Amazon Music",
        ["com.aspiro.tidal"] = "TIDAL",
        ["com.soundcloud.android"] = "SoundCloud",
        ["au.com.shiftyjelly.pocketcasts"] = "Pocket Casts",
        ["com.google.android.apps.podcasts"] = "Google Podcasts",
        ["fm.castbox.audiobook.radio.podcast"] = "Castbox",
        ["com.audible.application"] = "Audible",
        ["org.videolan.vlc"] = "VLC",
        ["com.netflix.mediaclient"] = "Netflix",
        ["com.brave.browser"] = "Brave",
        ["com.android.chrome"] = "Chrome",
        ["org.mozilla.firefox"] = "Firefox",
    };

    /// <summary>A known player's name, else the name of an app profile for the package, else the package's last part.</summary>
    private static string AppName(string package, OrielConfig config)
    {
        if (KnownPlayers.TryGetValue(package, out var known)) return known;
        if (config.Apps.FirstOrDefault(a => a.Package == package) is { } profile) return profile.DisplayName;
        var last = package.Split('.')[^1];
        return last.Length > 0 ? char.ToUpperInvariant(last[0]) + last[1..] : package;
    }

    private void UpdateHealth(PhoneHealth? h, bool windowsOpen)
    {
        HasHealth = h is not null;
        // Asleep only matters while windows are open: they turn black.
        IsAsleep = windowsOpen && (h?.IsAsleep ?? false);
        if (h is null) return;

        ThrottleText = $"Throttling: {h.ThrottlingName}";
        ThrottleOk = h.ThrottlingStatus == 0;
        ThrottleWarn = h.ThrottlingStatus is 1 or 2;
        ThrottleBad = h.ThrottlingStatus >= 3;

        // Temperatures: one box, thermometer colored by the hottest sensor (and throttling).
        HasTemps = h.Temperatures.Count > 0;
        var thermals = HealthLevels.ForThermals(h);
        (TempOk, TempWarn, TempBad) = Flags(thermals);
        if (HasTemps)
        {
            var hottest = h.Temperatures.MaxBy(t => t.Celsius)!;
            MaxTempText = Deg(hottest.Celsius);
            HottestText = $"hottest: {HealthLevels.SensorLabel(hottest.Name)}";
            ThermometerFill = Math.Round(ThermometerHidden + HealthLevels.ThermometerFill(hottest.Celsius) * ThermometerTube, 1);
            Sensors = h.Temperatures
                .OrderBy(t => HealthLevels.SensorOrder(t.Name)).ThenBy(t => t.Name, StringComparer.Ordinal)
                .Select(t => new SensorItem(HealthLevels.SensorLabel(t.Name), t.Name, Deg(t.Celsius), HealthLevels.ForTemperature(t.Celsius)))
                .ToList();
        }

        // Battery: drawn battery filled to the charge level.
        HasBattery = h.BatteryLevel is not null;
        if (h.BatteryLevel is { } level)
        {
            BatteryPercentText = $"{level}%";
            (BatteryOk, BatteryWarn, BatteryBad) = Flags(HealthLevels.ForBattery(level));
            BatteryFill = Math.Round(Math.Clamp(level, 3, 100) / 100.0 * BatteryInner, 1);
        }
        IsCharging = h.Charging != "no";
        ChargingText = IsCharging ? $"Charging ({h.Charging})" : "On battery";
        var detail = new List<string>();
        if (h.BatteryCelsius is { } bc) detail.Add(Deg(bc));
        if (h.CurrentMilliamps is { } ma) detail.Add($"{ma.ToString("+#;−#;0", CultureInfo.InvariantCulture)} mA");
        BatteryDetail = string.Join(" · ", detail);
    }

    private static (bool Ok, bool Warn, bool Bad) Flags(GaugeLevel level) =>
        (level == GaugeLevel.Ok, level == GaugeLevel.Warn, level == GaugeLevel.Bad);

    private static string Deg(double c) => c.ToString("0.0", CultureInfo.InvariantCulture) + " °C";

    private static string KindText(ConnectionKind kind) => kind switch
    {
        ConnectionKind.FixedPort => "fixed port",
        ConnectionKind.FixedPortViaMdns => "fixed port, found via mDNS",
        _ => "wireless debugging",
    };

    [RelayCommand]
    private void Reconnect() => main.Monitor?.Kick();

    [RelayCommand]
    private Task Reset() => main.Monitor?.ResetAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private Task Wake() => main.WakePhoneAsync();

    /// <summary>Set up phone (first run) / Pair again (when it stays unreachable, e.g. pairing revoked).</summary>
    [RelayCommand]
    private void SetUp() => main.SetUpPhone();

    [RelayCommand]
    private Task PlayPause() => SendMediaKey(IsMediaPlaying ? MediaKey.Pause : MediaKey.Play);

    [RelayCommand]
    private Task Next() => SendMediaKey(MediaKey.Next);

    [RelayCommand]
    private Task Previous() => SendMediaKey(MediaKey.Previous);

    private async Task SendMediaKey(MediaKey key)
    {
        if (main.Monitor is not { } monitor) return;
        try
        {
            await monitor.SendMediaKeyAsync(key);
        }
        catch (Exception e)
        {
            main.Log.Info($"Could not send {key} to the phone: {e.Message}");
        }
    }

    /// <summary>The person's OK to push the helper: nothing goes to the phone before this.</summary>
    [RelayCommand]
    private Task InstallMediaHelper() => RunMediaHelper(m => m.InstallMediaHelperAsync(), "install");

    [RelayCommand]
    private Task RemoveMediaHelper() => RunMediaHelper(m => m.RemoveMediaHelperAsync(), "remove");

    private async Task RunMediaHelper(Func<ConnectionMonitor, Task> action, string verb)
    {
        if (main.Monitor is not { } monitor || IsMediaHelperBusy) return;
        IsMediaHelperBusy = true;
        try
        {
            await action(monitor);
        }
        catch (Exception e)
        {
            main.Log.Info($"Could not {verb} the media helper: {e.Message}");
        }
        finally
        {
            IsMediaHelperBusy = false;
        }
    }

    [RelayCommand]
    private void ToggleMiniPlayer() => main.ToggleMiniPlayer();

    [RelayCommand]
    private void ToggleMiniPlayerOnTop() => MiniPlayerOnTop = !MiniPlayerOnTop;

    [RelayCommand]
    private void ShowMainWindow() => main.ShowMainWindow();

    [RelayCommand]
    private void SaveIp()
    {
        if (_currentIp is { } ip) main.SaveDeviceIp(ip);
    }
}
