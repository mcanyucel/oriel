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
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        // winget puts a link in WinGet\Links when it may create symlinks (Developer Mode or admin). Otherwise it adds
        // the package folder to PATH, which a process started before the install (or by the installer) doesn't see.
        var scrcpy = FirstExisting(
            config.ScrcpyPath,
            FindOnPath(Exe("scrcpy")),
            Path.Combine(localAppData, "Microsoft", "WinGet", "Links", Exe("scrcpy")),
            Path.Combine(programFiles, "WinGet", "Links", Exe("scrcpy")),
            FindInWinGetPackages(Path.Combine(localAppData, "Microsoft", "WinGet", "Packages")),
            FindInWinGetPackages(Path.Combine(programFiles, "WinGet", "Packages")))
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

    /// <summary>
    /// This process's PATH, then (Windows) the user's and machine's PATH as they are now in the registry, so tools
    /// installed after Oriel started are found without restarting it.
    /// </summary>
    private static string? FindOnPath(string exe)
    {
        var paths = new List<string?> { Environment.GetEnvironmentVariable("PATH") };
        if (OperatingSystem.IsWindows())
        {
            paths.Add(Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User));
            paths.Add(Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine));
        }
        return paths
            .SelectMany(p => (p ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(dir => Path.Combine(Environment.ExpandEnvironmentVariables(dir.Trim('"')), exe))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>scrcpy.exe in winget's package folder (<c>Genymobile.scrcpy_*\scrcpy-win64-v*\</c>), newest first.</summary>
    private static string? FindInWinGetPackages(string packagesDir)
    {
        try
        {
            if (!Directory.Exists(packagesDir)) return null;
            return Directory.EnumerateDirectories(packagesDir, "Genymobile.scrcpy_*")
                .SelectMany(d => Directory.EnumerateFiles(d, Exe("scrcpy"), SearchOption.AllDirectories))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"scrcpy (\d+\.\d+(?:\.\d+)?)")]
    private static partial Regex VersionLine();
}
