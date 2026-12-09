// SPDX-License-Identifier: GPL-3.0-or-later
using Oriel.Core.Adb;
using Oriel.Core.Apps;
using Oriel.Core.Phone;

namespace Oriel.Core.Tests;

public class ParserTests
{
    [Fact]
    public void Parses_adb_devices()
    {
        var devices = AdbParsers.ParseDevices("""
            List of devices attached
            192.168.1.60:5555	device
            adb-R5CW000XXXX-aB12cD._adb-tls-connect._tcp	offline
            emulator-5554	unauthorized

            """.ReplaceLineEndings("\r\n"));
        Assert.Equal(
            [new("192.168.1.60:5555", "device"), new("adb-R5CW000XXXX-aB12cD._adb-tls-connect._tcp", "offline"), new("emulator-5554", "unauthorized")],
            devices);
    }

    [Fact]
    public void Parses_mdns_services()
    {
        var services = AdbParsers.ParseMdnsServices("""
            List of discovered mdns services
            adb-R5CW000XXXX-aB12cD	_adb-tls-connect._tcp	192.168.1.60:41233
            adb-R5CW000XXXX	_adb._tcp.	192.168.1.60:5555
            """);
        Assert.Equal(
            [new("adb-R5CW000XXXX-aB12cD", "_adb-tls-connect._tcp", "192.168.1.60:41233"), new("adb-R5CW000XXXX", "_adb._tcp", "192.168.1.60:5555")],
            services);
    }

    [Fact]
    public void Parses_wlan_ip()
    {
        Assert.Equal("192.168.1.60", AdbParsers.ParseIpv4("33: wlan0    inet 192.168.1.60/24 brd 192.168.1.255 scope global wlan0\\       valid_lft forever"));
        Assert.Null(AdbParsers.ParseIpv4("Device \"wlan0\" does not exist."));
        Assert.Equal("10.0.0.2", AdbParsers.HostOf("10.0.0.2:5555"));
    }

    [Theory]
    [InlineData("Successfully paired to 192.168.1.50:37099 [guid=adb-R5CW000XXXX-aB12cD]", true, "adb-R5CW000XXXX-aB12cD")]
    [InlineData("Successfully paired to 192.168.1.50:37099", true, null)]
    [InlineData("Failed: Wrong password or connection was dropped.", false, null)]
    [InlineData("Failed: Successfully paired but server returned unknown response=3", false, null)]
    [InlineData("error: protocol fault (couldn't read status): connection reset", false, null)]
    public void Parses_adb_pair(string output, bool paired, string? guid)
    {
        Assert.Equal((paired, guid), AdbParsers.ParsePairResult(output));
    }

    private const string Thermal = """
        IsStatusOverride: false
        ThermalEventListeners:
        Thermal Status: 1
        Cached temperatures:
        	Temperature{mValue=99.0, mType=0, mName=AP, mStatus=0}
        HAL Ready: true
        HAL connection:
        	ThermalHAL 2.0 connected: yes
        Current temperatures from HAL:
        	Temperature{mValue=48.3, mType=0, mName=AP, mStatus=1}
        	Temperature{mValue=36.1, mType=2, mName=BAT, mStatus=0}
        	Temperature{mValue=0.0, mType=2, mName=SUBBAT, mStatus=0}
        	Temperature{mValue=38.5, mType=3, mName=SKIN, mStatus=0}
        Current cooling devices from HAL:
        	CoolingDevice{mValue=0, mType=2, mName=CPU0}
        """;

    private const string Battery = """
        Current Battery Service state:
          AC powered: false
          USB powered: true
          Wireless powered: false
          status: 2
          level: 78
          temperature: 315
          current now: -450
        """;

    [Fact]
    public void Parses_health_from_one_combined_poll()
    {
        var output = $"{Thermal}\n{HealthParser.Separator}\n{Battery}\n{HealthParser.Separator}\n  mWakefulness=Asleep\n";
        var h = HealthParser.ParseCombined(output, DateTimeOffset.UnixEpoch);

        Assert.Equal(1, h.ThrottlingStatus);
        Assert.Equal("light", h.ThrottlingName);
        Assert.Equal(["AP", "BAT", "SKIN"], h.Temperatures.Select(t => t.Name));   // live section only, SUBBAT 0.0 dropped
        Assert.Equal(48.3, h.Temperatures[0].Celsius);
        Assert.Equal(78, h.BatteryLevel);
        Assert.Equal(31.5, h.BatteryCelsius);
        Assert.Equal(-450, h.CurrentMilliamps);
        Assert.Equal("USB", h.Charging);
        Assert.True(h.IsAsleep);
    }

    [Fact]
    public void Health_tolerates_missing_sections()
    {
        var h = HealthParser.ParseCombined("", DateTimeOffset.UnixEpoch);
        Assert.Equal(-1, h.ThrottlingStatus);
        Assert.Equal("unknown", h.ThrottlingName);
        Assert.Empty(h.Temperatures);
        Assert.Null(h.BatteryLevel);
        Assert.Null(h.BatteryCelsius);
        Assert.Equal("no", h.Charging);
        Assert.False(h.IsAsleep);
    }

    [Fact]
    public void Parses_scrcpy_list_apps_including_wrapped_names()
    {
        var listed = AppListParser.ParseScrcpyList("""
            [server] INFO: Device: [samsung] samsung SM-S918B (Android 17)
            [server] INFO: List of apps:
             * Calculator                      com.sec.android.app.popupcalculator
             - Apple Music                     com.apple.android.music
             - A very long application name that wraps around
                                               com.example.longname
             - Wikipedia                       org.wikipedia
            """.ReplaceLineEndings("\r\n"));
        Assert.Equal(
            [("Calculator", "com.sec.android.app.popupcalculator", true),
             ("Apple Music", "com.apple.android.music", false),
             ("A very long application name that wraps around", "com.example.longname", false),
             ("Wikipedia", "org.wikipedia", false)],
            listed);
    }

    [Fact]
    public void Adds_sleeping_apps_that_scrcpy_leaves_out()
    {
        var listed = AppListParser.ParseScrcpyList("""
             * Calculator                      com.sec.android.app.popupcalculator
             - Wikipedia                       org.wikipedia
            """);
        var thirdParty = AppListParser.ParsePackages("package:org.wikipedia\npackage:com.fenerama.eksicep\npackage:com.example.plugin\n");
        var disabled = AppListParser.ParsePackages("package:com.fenerama.eksicep\n");

        var apps = AppListParser.Merge(listed, thirdParty, disabled);

        Assert.Equal(
            ["org.wikipedia", "com.fenerama.eksicep", "com.example.plugin", "com.sec.android.app.popupcalculator"],
            apps.Select(a => a.Package));
        var eksi = apps.Single(a => a.Package == "com.fenerama.eksicep");
        Assert.False(eksi.InLauncherList);
        Assert.True(eksi.IsDisabled);
    }
}
