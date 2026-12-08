// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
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

/// <summary>The phone bar: connection, health, wake, IP hint.</summary>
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
    [ObservableProperty] public partial string? SetupError { get; set; }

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
                "Pair the phone with this PC once (Settings > Developer options > Wireless debugging), " +
                "or plug it in with USB and allow debugging. Then click Set up phone.",
            _ => null,
        };

        _currentIp = c?.PhoneIp;
        IpHint = c?.PhoneIp is { } ip && ip != device.Ip?.Trim()
            ? $"The phone is now at {ip}, but the config says {(string.IsNullOrWhiteSpace(device.Ip) ? "nothing" : device.Ip)}. " +
              "Saving it makes reconnecting faster (a DHCP reservation on the router keeps it fixed)."
            : null;

        UpdateHealth(IsConnected ? monitor!.Health : null, windowsOpen);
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
    private Task Wake() => main.Monitor?.WakeAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private Task Detect() => main.DetectPhoneAsync();

    [RelayCommand]
    private void SaveIp()
    {
        if (_currentIp is { } ip) main.SaveDeviceIp(ip);
    }
}
