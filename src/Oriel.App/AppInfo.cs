// SPDX-License-Identifier: GPL-3.0-or-later
using System.Reflection;
using Bridgewiz.AppUpdate;

namespace Oriel.App;

/// <summary>What the About screen and the update check say about this build. The version is the csproj's.</summary>
internal static class AppInfo
{
    /// <summary>The product name; the update server also knows the app by this name.</summary>
    public const string Name = "Oriel";

    public const string Website = "https://github.com/mcanyucel/oriel";
    public const string Releases = Website + "/releases";
    public const string License = Website + "/blob/main/LICENSE";

    /// <summary>The update server (github.com/mcanyucel/app-update-server); the config's updateServer overrides it.</summary>
    private static readonly Uri UpdateServer = new("https://software.mustafacanyucel.com/");

    private static readonly Assembly Assembly = typeof(AppInfo).Assembly;

    /// <summary>&lt;Version&gt; from the csproj, plus the git commit it was built from.</summary>
    public static string FullVersion { get; } =
        Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    public static string Copyright { get; } = Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "";

    public static UpdateOptions UpdateOptions(string? server) => new()
    {
        AppName = Name,
        CurrentVersion = Assembly.GetName().Version ?? new Version(0, 0, 0),
        Server = Uri.TryCreate(server, UriKind.Absolute, out var uri) ? uri : UpdateServer,
    };
}
