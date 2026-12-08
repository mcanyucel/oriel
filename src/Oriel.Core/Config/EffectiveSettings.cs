// SPDX-License-Identifier: GPL-3.0-or-later
namespace Oriel.Core.Config;

/// <summary>An app's settings after falling back to the config's defaults and then to the built-in ones.</summary>
public sealed record EffectiveSettings(
    string Display,
    bool Audio,
    bool ForceRestart,
    bool TurnScreenOff,
    bool KeepActive,
    bool NoSystemDecorations,
    bool AlwaysOnTop,
    string? ImePolicy,
    string? VideoCodec,
    string? VideoBitRate,
    string? MaxFps,
    IReadOnlyList<string> ExtraArgs)
{
    /// <summary>480 × 667 dp: phone layout, and fits a 1080p monitor.</summary>
    public const string DefaultDisplay = "720x1000/240";

    public static readonly EffectiveSettings BuiltIn = Resolve(null, null);

    public static EffectiveSettings Resolve(AppSettings? app, AppSettings? defaults) => new(
        Display: Str(app?.Display, defaults?.Display) ?? DefaultDisplay,
        Audio: app?.Audio ?? defaults?.Audio ?? false,
        ForceRestart: app?.ForceRestart ?? defaults?.ForceRestart ?? false,
        TurnScreenOff: app?.TurnScreenOff ?? defaults?.TurnScreenOff ?? true,
        KeepActive: app?.KeepActive ?? defaults?.KeepActive ?? true,
        NoSystemDecorations: app?.NoSystemDecorations ?? defaults?.NoSystemDecorations ?? false,
        AlwaysOnTop: app?.AlwaysOnTop ?? defaults?.AlwaysOnTop ?? false,
        ImePolicy: Str(app?.ImePolicy, defaults?.ImePolicy),
        VideoCodec: Str(app?.VideoCodec, defaults?.VideoCodec),
        VideoBitRate: Str(app?.VideoBitRate, defaults?.VideoBitRate),
        MaxFps: Str(app?.MaxFps, defaults?.MaxFps),
        // Defaults first, then the app's own: later flags win in scrcpy.
        ExtraArgs: [.. defaults?.ExtraArgs ?? [], .. app?.ExtraArgs ?? []]);

    private static string? Str(string? app, string? defaults) =>
        !string.IsNullOrWhiteSpace(app) ? app.Trim() : !string.IsNullOrWhiteSpace(defaults) ? defaults.Trim() : null;
}
