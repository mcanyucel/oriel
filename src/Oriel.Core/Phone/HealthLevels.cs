// SPDX-License-Identifier: GPL-3.0-or-later
namespace Oriel.Core.Phone;

public enum GaugeLevel
{
    Ok,
    Warn,
    Bad,
}

/// <summary>Color thresholds for the phone bar's thermometer and battery.</summary>
public static class HealthLevels
{
    public const double WarmCelsius = 40;
    public const double HotCelsius = 50;

    /// <summary>Thermometer scale: empty at <see cref="ScaleMinCelsius"/>, full at <see cref="ScaleMaxCelsius"/>.</summary>
    public const double ScaleMinCelsius = 20;
    public const double ScaleMaxCelsius = 60;

    public static GaugeLevel ForTemperature(double celsius) =>
        celsius >= HotCelsius ? GaugeLevel.Bad : celsius >= WarmCelsius ? GaugeLevel.Warn : GaugeLevel.Ok;

    /// <summary>
    /// From the hottest sensor, raised by Android's own throttling status: from "moderate" (2) the video
    /// encoder throttles, so never show green then; "severe" (3) and up is red.
    /// </summary>
    public static GaugeLevel ForThermals(PhoneHealth health)
    {
        var level = health.Temperatures.Count == 0
            ? GaugeLevel.Ok
            : ForTemperature(health.Temperatures.Max(t => t.Celsius));
        var throttling = health.ThrottlingStatus switch
        {
            >= 3 => GaugeLevel.Bad,
            2 => GaugeLevel.Warn,
            _ => GaugeLevel.Ok,
        };
        return (GaugeLevel)Math.Max((int)level, (int)throttling);
    }

    public static GaugeLevel ForBattery(int percent) =>
        percent <= 15 ? GaugeLevel.Bad : percent <= 35 ? GaugeLevel.Warn : GaugeLevel.Ok;

    /// <summary>0..1 thermometer fill; never completely empty so the color stays visible.</summary>
    public static double ThermometerFill(double celsius) =>
        Math.Clamp((celsius - ScaleMinCelsius) / (ScaleMaxCelsius - ScaleMinCelsius), 0.08, 1);

    /// <summary>Friendlier names for the thermal HAL sensors seen on Samsung phones; others keep their own.</summary>
    public static string SensorLabel(string name) => name switch
    {
        "AP" => "SoC",
        "PA" => "Modem",
        "BAT" => "Battery",
        "MAINBATRAW" => "Battery raw",
        "SKIN" => "Skin",
        "USB" => "USB port",
        "CPU" => "CPU",
        "GPU" => "GPU",
        _ => name,
    };

    /// <summary>Display order: the readings people care about first.</summary>
    public static int SensorOrder(string name) => name switch
    {
        "AP" => 0,
        "SKIN" => 1,
        "BAT" => 2,
        "PA" => 3,
        "USB" => 4,
        "MAINBATRAW" => 5,
        _ => 10,
    };
}
