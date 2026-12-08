// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text.RegularExpressions;

namespace Oriel.Core.Phone;

/// <summary>A thermal HAL sensor (AP = SoC, PA = modem amplifier, BAT, SKIN, USB, ...).</summary>
public sealed record SensorReading(string Name, double Celsius, int Status);

public sealed record PhoneHealth(
    DateTimeOffset Time,
    int ThrottlingStatus,
    IReadOnlyList<SensorReading> Temperatures,
    int? BatteryLevel,
    double? BatteryCelsius,
    int? CurrentMilliamps,
    string Charging,
    string? Wakefulness)
{
    public string ThrottlingName => HealthParser.StatusName(ThrottlingStatus);

    /// <summary>Virtual displays stop rendering while asleep (locked is fine), so windows go black.</summary>
    public bool IsAsleep => Wakefulness is "Asleep" or "Dozing";
}

/// <summary>Port of status.ps1's parsing, plus the phone's wakefulness for the "phone asleep" hint.</summary>
public static partial class HealthParser
{
    public const string Separator = "===ORIEL===";

    /// <summary>One adb round trip for the whole poll.</summary>
    public const string ShellCommand =
        "dumpsys thermalservice; echo " + Separator + "; dumpsys battery; echo " + Separator +
        "; dumpsys power | grep -m1 mWakefulness=";

    private static readonly string[] StatusNames = ["none", "light", "moderate", "severe", "critical", "emergency", "shutdown"];

    public static string StatusName(int status) =>
        status >= 0 && status < StatusNames.Length ? StatusNames[status] : "unknown";

    public static PhoneHealth ParseCombined(string output, DateTimeOffset time)
    {
        var parts = output.Split(Separator);
        return Parse(parts[0], parts.Length > 1 ? parts[1] : "", parts.Length > 2 ? parts[2] : "", time);
    }

    public static PhoneHealth Parse(string thermal, string battery, string power, DateTimeOffset time)
    {
        var status = ThermalStatus().Match(thermal) is { Success: true } s ? int.Parse(s.Groups[1].Value, CultureInfo.InvariantCulture) : -1;

        // Only the live HAL section, not the cached one.
        var hal = HalSection().Match(thermal) is { Success: true } h ? h.Groups[1].Value : thermal;
        var temps = new List<SensorReading>();
        foreach (Match m in Temperature().Matches(hal))
        {
            var celsius = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (celsius == 0) continue;   // unused sensors (e.g. SUBBAT on single-battery phones)
            temps.Add(new SensorReading(m.Groups[3].Value.Trim(), celsius, int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture)));
        }

        var temperature = IntField(battery, "temperature");
        string[] sources = ["AC", "USB", "Wireless"];
        var powered = sources.Where(src => Regex.IsMatch(battery, $@"(?m)^\s*{src} powered: true")).ToList();

        return new PhoneHealth(
            time,
            status,
            temps,
            IntField(battery, "level"),
            temperature / 10.0,
            IntField(battery, "current now"),
            powered.Count > 0 ? string.Join('+', powered) : "no",
            Wakefulness().Match(power) is { Success: true } w ? w.Groups[1].Value : null);
    }

    private static int? IntField(string text, string key)
    {
        var m = Regex.Match(text, $@"(?m)^\s*{Regex.Escape(key)}: (-?\d+)");
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    [GeneratedRegex(@"Thermal Status: (\d+)")]
    private static partial Regex ThermalStatus();

    [GeneratedRegex(@"Current temperatures from HAL:(.*?)(?:Current cooling devices|$)", RegexOptions.Singleline)]
    private static partial Regex HalSection();

    [GeneratedRegex(@"Temperature\{mValue=(-?[\d.]+), mType=(-?\d+), mName=([^,]+), mStatus=(\d+)\}")]
    private static partial Regex Temperature();

    [GeneratedRegex(@"mWakefulness=(\w+)")]
    private static partial Regex Wakefulness();
}
