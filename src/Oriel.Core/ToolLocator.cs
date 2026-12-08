// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;
using Oriel.Core.Adb;
using Oriel.Core.Config;

namespace Oriel.Core;

public sealed record ToolPaths(string Adb, string Scrcpy)
{
    /// <summary>scrcpy honours this and then does not use its bundled adb.</summary>
    public IReadOnlyDictionary<string, string> ScrcpyEnvironment => new Dictionary<string, string> { ["ADB"] = Adb };
}

public sealed class ToolNotFoundException(string message) : Exception(message);

public static partial class ToolLocator
{
    public static readonly Version MinimumScrcpy = new(3, 0);

    /// <summary>
    /// Prefers the Android SDK's adb so Android Studio and scrcpy share one adb server (different adb
    /// versions keep killing each other's server, which looks exactly like random disconnects).
    /// </summary>
    public static ToolPaths Locate(OrielConfig config)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var scrcpy = FirstExisting(
            config.ScrcpyPath,
            FindOnPath(Exe("scrcpy")),
            Path.Combine(localAppData, "Microsoft", "WinGet", "Links", Exe("scrcpy")))
            ?? throw new ToolNotFoundException("scrcpy not found. Install it (winget install Genymobile.scrcpy), or set \"scrcpyPath\" in profiles.json.");

        var adb = FirstExisting(
            config.AdbPath,
            SdkTool(Environment.GetEnvironmentVariable("ANDROID_HOME")),
            SdkTool(Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")),
            SdkTool(Path.Combine(localAppData, "Android", "Sdk")),
            FindOnPath(Exe("adb")),
            // scrcpy's Windows release ships its own adb; a WinGet "Links" shim points elsewhere, so resolve it.
            Path.Combine(Path.GetDirectoryName(ResolveLink(scrcpy))!, Exe("adb")))
            ?? throw new ToolNotFoundException("adb not found. Install Android platform-tools, or set \"adbPath\" in profiles.json.");

        return new ToolPaths(adb, scrcpy);
    }

    public static async Task<Version?> GetScrcpyVersionAsync(string scrcpyPath, CancellationToken ct = default)
    {
        try
        {
            var r = await ProcessRunner.RunAsync(scrcpyPath, ["--version"], TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            var m = VersionLine().Match(r.Output);
            return m.Success ? Version.Parse(m.Groups[1].Value) : null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    private static string ResolveLink(string path)
    {
        try
        {
            return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        }
        catch (IOException)
        {
            return path;
        }
    }

    private static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    private static string? SdkTool(string? sdk) =>
        string.IsNullOrWhiteSpace(sdk) ? null : Path.Combine(sdk, "platform-tools", Exe("adb"));

    private static string? FirstExisting(params string?[] candidates) =>
        candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c) && File.Exists(c));

    private static string? FindOnPath(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(dir => Path.Combine(dir, exe))
            .FirstOrDefault(File.Exists);

    [GeneratedRegex(@"scrcpy (\d+\.\d+(?:\.\d+)?)")]
    private static partial Regex VersionLine();
}
