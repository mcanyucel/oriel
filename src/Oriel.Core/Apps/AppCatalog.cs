// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;
using Oriel.Core.Adb;

namespace Oriel.Core.Apps;

/// <param name="InLauncherList">False for apps <c>scrcpy --list-apps</c> leaves out (asleep, or no launcher entry).</param>
/// <param name="IsDisabled">Disabled or "disabled until used" (Samsung's sleeping apps, <c>enabled=4</c>). They still launch.</param>
public sealed record PhoneApp(string Name, string Package, bool IsSystem, bool InLauncherList, bool IsDisabled);

/// <summary>
/// Lists apps on the phone. <c>scrcpy --list-apps</c> gives display names but leaves out apps Samsung has put to
/// sleep (e.g. eksicep), although <c>--start-app</c> still launches them, so third-party packages from
/// <c>pm list packages</c> that it missed are added under their package name.
/// </summary>
public sealed class AppCatalog(ToolPaths tools, AdbClient adb)
{
    public async Task<IReadOnlyList<PhoneApp>> ListAsync(string serial, CancellationToken ct = default)
    {
        var listing = ProcessRunner.RunAsync(tools.Scrcpy, [$"--serial={serial}", "--list-apps"], TimeSpan.FromSeconds(30), ct, tools.ScrcpyEnvironment);
        var thirdParty = adb.ShellAsync(serial, "pm list packages -3", ct: ct);
        var disabled = adb.ShellAsync(serial, "pm list packages -d", ct: ct);
        await Task.WhenAll(listing, thirdParty, disabled).ConfigureAwait(false);

        var listed = AppListParser.ParseScrcpyList(listing.Result.Output);
        if (listed.Count == 0 && listing.Result.ExitCode != 0)
            throw new InvalidOperationException($"scrcpy --list-apps failed:\n{listing.Result.Output}");
        return AppListParser.Merge(listed, AppListParser.ParsePackages(thirdParty.Result.Output), AppListParser.ParsePackages(disabled.Result.Output));
    }
}

public static partial class AppListParser
{
    /// <summary>
    /// App lines look like <c> * Name   package</c> (system) or <c> - Name   package</c> (user).
    /// Long names wrap: the package then sits alone on the next line.
    /// </summary>
    public static IReadOnlyList<(string Name, string Package, bool IsSystem)> ParseScrcpyList(string output)
    {
        var apps = new List<(string, string, bool)>();
        (bool System, string Name)? pending = null;
        foreach (var line in output.Split('\n'))
        {
            if (FullLine().Match(line) is { Success: true } full)
            {
                apps.Add((full.Groups[2].Value, full.Groups[3].Value, full.Groups[1].Value == "*"));
                pending = null;
            }
            else if (NameOnly().Match(line) is { Success: true } name)
            {
                pending = (name.Groups[1].Value == "*", name.Groups[2].Value);
            }
            else if (pending is { } p && PackageOnly().Match(line) is { Success: true } pkg)
            {
                apps.Add((p.Name, pkg.Groups[1].Value, p.System));
                pending = null;
            }
        }
        return apps;
    }

    /// <summary><c>package:com.example</c> lines from <c>pm list packages</c>.</summary>
    public static IReadOnlySet<string> ParsePackages(string output) =>
        PackageLine().Matches(output).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

    public static IReadOnlyList<PhoneApp> Merge(
        IReadOnlyList<(string Name, string Package, bool IsSystem)> listed,
        IReadOnlySet<string> thirdParty,
        IReadOnlySet<string> disabled)
    {
        var result = listed
            .GroupBy(a => a.Package, StringComparer.Ordinal).Select(g => g.First())
            .Select(a => new PhoneApp(a.Name, a.Package, a.IsSystem, InLauncherList: true, disabled.Contains(a.Package)))
            .ToList();
        var known = result.Select(a => a.Package).ToHashSet(StringComparer.Ordinal);
        result.AddRange(thirdParty
            .Where(p => !known.Contains(p))
            .Select(p => new PhoneApp(p, p, IsSystem: false, InLauncherList: false, disabled.Contains(p))));
        return result
            // User apps, then sleeping ones scrcpy missed (likely real apps), then packages without a launcher
            // entry (plugins, keyboards...), then system apps.
            .OrderBy(a => a.IsSystem)
            .ThenBy(a => a.InLauncherList ? 0 : a.IsDisabled ? 1 : 2)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    [GeneratedRegex(@"^\s+([*-])\s+(.+?)\s{2,}(\S+)\s*$")]
    private static partial Regex FullLine();

    [GeneratedRegex(@"^\s+([*-])\s+(.+?)\s*$")]
    private static partial Regex NameOnly();

    [GeneratedRegex(@"^\s+([A-Za-z][\w]*(?:\.[A-Za-z_][\w]*)+)\s*$")]
    private static partial Regex PackageOnly();

    [GeneratedRegex(@"^package:(\S+)", RegexOptions.Multiline)]
    private static partial Regex PackageLine();
}
