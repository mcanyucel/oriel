// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Oriel.Core.Config;

/// <summary>
/// profiles.json. The Phase 0 scripts read the same file, so key names must stay compatible with them.
/// Unknown keys are kept (<see cref="JsonExtensionDataAttribute"/>) so saving from the app never drops anything.
/// </summary>
public sealed class OrielConfig
{
    public string? AdbPath { get; set; }
    public string? ScrcpyPath { get; set; }
    public DeviceConfig Device { get; set; } = new();
    public AppSettings Defaults { get; set; } = new();
    public List<AppProfile> Apps { get; set; } = [];
    public MiniPlayerConfig? MiniPlayer { get; set; }

    /// <summary>Look for a new version at startup. Null: not asked yet, so the app asks (the About screen) and doesn't check.</summary>
    public bool? CheckForUpdates { get; set; }
    /// <summary>The version the user chose to skip.</summary>
    public string? SkippedVersion { get; set; }
    /// <summary>Another update server, for testing a release.</summary>
    public string? UpdateServer { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    public AppProfile? FindApp(string id) =>
        Apps.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>A profile id derived from <paramref name="name"/> that no other profile uses.</summary>
    public string NewAppId(string name)
    {
        // FormD splits "ş" into "s" + cedilla, so diacritics drop and the letter stays.
        var slug = new string(name.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD)
            .Where(char.IsAsciiLetterOrDigit).ToArray());
        if (slug.Length == 0) slug = "app";
        var id = slug;
        for (var i = 2; FindApp(id) is not null; i++) id = slug + i;
        return id;
    }
}

public sealed class DeviceConfig
{
    public string? Name { get; set; }
    /// <summary>Hardware serial (<c>getprop ro.serialno</c>); used to find the phone's mDNS services.</summary>
    public string? Serial { get; set; }
    public string? Ip { get; set; }
    public int? Port { get; set; }
    public bool? AutoTcpip { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonIgnore] public int EffectivePort => Port ?? 5555;
    [JsonIgnore] public bool EffectiveAutoTcpip => AutoTcpip ?? true;
    [JsonIgnore] public bool IsConfigured => !string.IsNullOrWhiteSpace(Serial);
}

/// <summary>Settings an app profile can set; anything left null comes from <see cref="OrielConfig.Defaults"/>.</summary>
public class AppSettings
{
    public string? Display { get; set; }
    public bool? Audio { get; set; }
    public bool? ForceRestart { get; set; }
    public bool? TurnScreenOff { get; set; }
    public bool? KeepActive { get; set; }
    public bool? NoSystemDecorations { get; set; }
    public bool? AlwaysOnTop { get; set; }
    public string? ImePolicy { get; set; }
    public string? VideoCodec { get; set; }
    [JsonConverter(typeof(StringOrNumberConverter))] public string? VideoBitRate { get; set; }
    [JsonConverter(typeof(StringOrNumberConverter))] public string? MaxFps { get; set; }
    public List<string>? ExtraArgs { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class AppProfile : AppSettings
{
    [JsonPropertyOrder(-3)] public string Id { get; set; } = "";
    [JsonPropertyOrder(-2)] public string? Name { get; set; }
    [JsonPropertyOrder(-1)] public string Package { get; set; } = "";
    public WindowPlacement? Window { get; set; }

    [JsonIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Id : Name;
}

/// <summary>The mini player window: where it was last left, and whether it stays on top (default: yes).</summary>
public sealed class MiniPlayerConfig
{
    public int? X { get; set; }
    public int? Y { get; set; }
    public bool? AlwaysOnTop { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonIgnore] public bool EffectiveAlwaysOnTop => AlwaysOnTop ?? true;
}

public sealed class WindowPlacement
{
    public int? X { get; set; }
    public int? Y { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = true,
    NewLine = "\n",   // the repo keeps JSON with LF (.gitattributes)
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(OrielConfig))]
internal sealed partial class ConfigJsonContext : JsonSerializerContext;
