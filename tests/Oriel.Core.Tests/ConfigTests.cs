// SPDX-License-Identifier: GPL-3.0-or-later
using Oriel.Core.Config;
using Oriel.Core.Sessions;

namespace Oriel.Core.Tests;

public class ConfigTests
{
    // Shape of the real config/profiles.json used with the Phase 0 scripts.
    private const string ScriptsConfig = """
        {
          "device": { "name": "Galaxy S23 Ultra", "serial": "R5CW000XXXX", "ip": "192.168.1.50", "port": 5555, "autoTcpip": true },
          "defaults": { "display": "720x1000/240", "audio": false, "forceRestart": false, "extraArgs": [] },
          "apps": [
            { "id": "eksicep", "name": "Eksicep", "package": "com.fenerama.eksicep" },
            { "id": "applemusic", "name": "Apple Music", "package": "com.apple.android.music", "display": "450x900/150", "keepActive": false },
            { "id": "doomsday", "name": "Doomsday", "package": "com.igg.android.doomsdaylastsurvivors", "display": "1600x900/320", "extraArgs": ["--print-fps"] },
            { "id": "mail", "name": "Mail", "package": "eu.faircode.email", "window": { "x": 100, "y": 40 }, "extraArgs": ["--display-ime-policy=local"] }
          ]
        }
        """;

    private static IReadOnlyList<string> ArgsFor(OrielConfig cfg, string id, string serial = "192.168.1.60:5555")
    {
        var app = cfg.FindApp(id)!;
        return ScrcpyArgs.Build(app, EffectiveSettings.Resolve(app, cfg.Defaults), serial);
    }

    [Theory]
    // Copied from logs/launcher.log, as launch.ps1 built them.
    [InlineData("doomsday", "--serial=192.168.1.60:5555 --new-display=1600x900/320 --start-app=com.igg.android.doomsdaylastsurvivors --no-audio --turn-screen-off --keep-active --window-title=Doomsday --print-fps")]
    [InlineData("applemusic", "--serial=192.168.1.60:5555 --new-display=450x900/150 --start-app=com.apple.android.music --no-audio --turn-screen-off --window-title=Apple Music")]
    [InlineData("eksicep", "--serial=192.168.1.60:5555 --new-display=720x1000/240 --start-app=com.fenerama.eksicep --no-audio --turn-screen-off --keep-active --window-title=Eksicep")]
    [InlineData("mail", "--serial=192.168.1.60:5555 --new-display=720x1000/240 --start-app=eu.faircode.email --no-audio --turn-screen-off --keep-active --window-title=Mail --window-x=100 --window-y=40 --display-ime-policy=local")]
    public void Builds_the_same_scrcpy_arguments_as_launch_ps1(string id, string expected)
    {
        Assert.Equal(expected, string.Join(' ', ArgsFor(ConfigStore.Parse(ScriptsConfig), id)));
    }

    [Fact]
    public void App_settings_override_defaults_and_extra_args_append()
    {
        var cfg = ConfigStore.Parse("""
            { "defaults": { "forceRestart": true, "audio": true, "videoBitRate": 8000000, "extraArgs": ["--a"] },
              "apps": [ { "id": "x", "package": "com.x", "audio": false, "videoBitRate": "16M", "maxFps": 60, "extraArgs": ["--b"] } ] }
            """);
        var args = ArgsFor(cfg, "x", "s");
        Assert.Contains("--start-app=+com.x", args);
        Assert.Contains("--no-audio", args);
        Assert.Contains("--video-bit-rate=16M", args);
        Assert.Contains("--max-fps=60", args);
        Assert.Contains("--window-title=x", args);   // no name: the id
        Assert.Equal(["--a", "--b"], args.TakeLast(2));
    }

    [Fact]
    public void Round_trip_keeps_unknown_keys_and_numbers()
    {
        var cfg = ConfigStore.Parse("""
            { "futureTopLevel": { "a": 1 },
              "device": { "serial": "S", "futureDeviceKey": true },
              "apps": [ { "id": "x", "package": "com.x", "maxFps": 60, "notYetKnown": "keep me" } ] }
            """);
        var json = ConfigStore.Serialize(cfg);
        Assert.Contains("\"futureTopLevel\"", json);
        Assert.Contains("\"futureDeviceKey\": true", json);
        Assert.Contains("\"notYetKnown\": \"keep me\"", json);
        Assert.Contains("\"maxFps\": 60", json);
        Assert.DoesNotContain("null", json);
        // id, name, package first, as people write them.
        Assert.Matches("\"id\": \"x\",\\s+\"package\": \"com.x\",\\s+\"maxFps\"", json);

        var again = ConfigStore.Parse(json);
        Assert.Equal("keep me", again.Apps[0].Extra!["notYetKnown"].GetString());
    }

    [Fact]
    public void New_app_ids_are_unique_slugs()
    {
        var cfg = ConfigStore.Parse(ScriptsConfig);
        Assert.Equal("eksicep2", cfg.NewAppId("Eksicep"));
        Assert.Equal("eksicep2", cfg.NewAppId("Ekşicep"));   // diacritics dropped
        Assert.Equal("youtubemusic", cfg.NewAppId("YouTube Music"));
        Assert.Equal("app", cfg.NewAppId("!?"));
    }

    [Theory]
    [InlineData("720x1000/240", "480 × 667 dp, phone layout")]
    [InlineData("1600x900/320", "800 × 450 dp, phone layout")]
    [InlineData("1600x1000/160", "1600 × 1000 dp, tablet layout")]
    [InlineData("1000x800", "DPI chosen by the phone")]
    public void Display_spec_describes_the_layout(string text, string expected)
    {
        Assert.Equal(expected, DisplaySpec.TryParse(text)!.DescribeLayout());
    }

    [Theory]
    [InlineData("")]
    [InlineData("720x1000x240")]
    [InlineData("big")]
    public void Display_spec_rejects_garbage(string text) => Assert.Null(DisplaySpec.TryParse(text));

    [Fact]
    public void Update_checks_are_undecided_until_the_user_chooses()
    {
        var cfg = ConfigStore.Parse(ScriptsConfig);
        Assert.Null(cfg.CheckForUpdates);
        Assert.DoesNotContain("checkForUpdates", ConfigStore.Serialize(cfg));

        cfg.CheckForUpdates = false;   // "no" is an answer too, and must not turn back into "not asked"
        cfg.SkippedVersion = "0.3.0";
        var again = ConfigStore.Parse(ConfigStore.Serialize(cfg));
        Assert.False(again.CheckForUpdates);
        Assert.Equal("0.3.0", again.SkippedVersion);
    }

    [Fact]
    public void Finds_the_scripts_config_by_walking_up()
    {
        var root = Directory.CreateTempSubdirectory("oriel-test-");
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "scripts"));
            Directory.CreateDirectory(Path.Combine(root.FullName, "config"));
            File.WriteAllText(Path.Combine(root.FullName, "scripts", "Common.ps1"), "");
            File.WriteAllText(Path.Combine(root.FullName, "config", "profiles.json"), "{}");
            var deep = Directory.CreateDirectory(Path.Combine(root.FullName, "src", "Oriel.App", "bin", "Debug"));
            Assert.Equal(Path.Combine(root.FullName, "config", "profiles.json"), ConfigStore.FindScriptsConfig(deep.FullName));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
