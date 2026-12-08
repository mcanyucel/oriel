// SPDX-License-Identifier: GPL-3.0-or-later
using Oriel.Core.Phone;

namespace Oriel.Core.Tests;

public class HealthLevelTests
{
    private static PhoneHealth Health(int throttling, params double[] temps) => new(
        DateTimeOffset.UnixEpoch, throttling,
        temps.Select((t, i) => new SensorReading($"S{i}", t, 0)).ToList(),
        null, null, null, "no", null);

    [Theory]
    [InlineData(0, GaugeLevel.Ok, 35.2, 33.8)]
    [InlineData(0, GaugeLevel.Warn, 35.2, 41.0)]   // the hottest sensor decides
    [InlineData(0, GaugeLevel.Bad, 50.0, 30.0)]
    [InlineData(1, GaugeLevel.Ok, 38.0)]           // "light" throttling alone stays green
    [InlineData(2, GaugeLevel.Warn, 38.0)]         // "moderate": encoder throttles
    [InlineData(3, GaugeLevel.Bad, 38.0)]
    [InlineData(2, GaugeLevel.Bad, 55.0)]          // never lowers the temperature's level
    [InlineData(0, GaugeLevel.Ok)]                 // no readings
    public void Thermals_follow_the_hottest_sensor_and_throttling(int throttling, GaugeLevel expected, params double[] temps)
    {
        Assert.Equal(expected, HealthLevels.ForThermals(Health(throttling, temps)));
    }

    [Theory]
    [InlineData(100, GaugeLevel.Ok)]
    [InlineData(36, GaugeLevel.Ok)]
    [InlineData(35, GaugeLevel.Warn)]
    [InlineData(16, GaugeLevel.Warn)]
    [InlineData(15, GaugeLevel.Bad)]
    [InlineData(0, GaugeLevel.Bad)]
    public void Battery_levels(int percent, GaugeLevel expected) =>
        Assert.Equal(expected, HealthLevels.ForBattery(percent));

    [Fact]
    public void Thermometer_fill_is_clamped()
    {
        Assert.Equal(0.08, HealthLevels.ThermometerFill(5));
        Assert.Equal(0.5, HealthLevels.ThermometerFill(40));
        Assert.Equal(1, HealthLevels.ThermometerFill(75));
    }
}
