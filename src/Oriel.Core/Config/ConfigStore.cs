// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using System.Text.Json;

namespace Oriel.Core.Config;

/// <summary>Loads and saves profiles.json (default: %APPDATA%\Oriel\profiles.json).</summary>
public sealed class ConfigStore
{
    private ConfigStore(string filePath, OrielConfig config, string? importedFrom)
    {
        FilePath = filePath;
        Config = config;
        ImportedFrom = importedFrom;
    }

    public string FilePath { get; }
    public OrielConfig Config { get; }

    /// <summary>Set when this run copied the Phase 0 scripts' config/profiles.json into place.</summary>
    public string? ImportedFrom { get; }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Oriel", "profiles.json");

    /// <summary>
    /// Opens <paramref name="path"/>, or the default location. If the default file does not exist yet and
    /// the app runs from a checkout that has a scripts config, that file is copied over (byte for byte), and
    /// from then on the scripts use the copy too (see scripts/Common.ps1).
    /// </summary>
    /// <exception cref="JsonException">The file is not valid JSON.</exception>
    public static ConfigStore Open(string? path = null)
    {
        string? imported = null;
        if (path is null)
        {
            path = DefaultPath;
            if (!File.Exists(path) && FindScriptsConfig(AppContext.BaseDirectory) is { } legacy)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(legacy, path);
                imported = legacy;
            }
        }

        var config = File.Exists(path) ? Parse(File.ReadAllText(path, Encoding.UTF8)) : new OrielConfig();
        return new ConfigStore(path, config, imported);
    }

    public static OrielConfig Parse(string json) =>
        JsonSerializer.Deserialize(json, ConfigJsonContext.Default.OrielConfig) ?? new OrielConfig();

    public static string Serialize(OrielConfig config) =>
        JsonSerializer.Serialize(config, ConfigJsonContext.Default.OrielConfig);

    /// <summary>Writes the config atomically (temp file + rename), so the scripts never read half a file.</summary>
    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, Serialize(Config) + "\n", new UTF8Encoding(false));
        File.Move(tmp, FilePath, overwrite: true);
    }

    /// <summary>Walks up from <paramref name="start"/> to a checkout root that has scripts/Common.ps1 and config/profiles.json.</summary>
    internal static string? FindScriptsConfig(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            var config = Path.Combine(dir.FullName, "config", "profiles.json");
            if (File.Exists(config) && File.Exists(Path.Combine(dir.FullName, "scripts", "Common.ps1"))) return config;
        }
        return null;
    }
}
