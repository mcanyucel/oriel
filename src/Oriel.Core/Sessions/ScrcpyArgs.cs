// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using Oriel.Core.Config;

namespace Oriel.Core.Sessions;

/// <summary>Port of Get-ScrcpyArgs from scripts/launch.ps1 (same flags, same order).</summary>
public static class ScrcpyArgs
{
    public static IReadOnlyList<string> Build(AppProfile app, EffectiveSettings s, string serial)
    {
        var a = new List<string>
        {
            $"--serial={serial}",
            $"--new-display={s.Display}",
            $"--start-app={(s.ForceRestart ? "+" : "")}{app.Package}",
        };

        if (!s.Audio) a.Add("--no-audio");   // audio stays on the phone (and its BT headphones)
        if (s.TurnScreenOff) a.Add("--turn-screen-off");
        if (s.KeepActive) a.Add("--keep-active");
        if (s.NoSystemDecorations) a.Add("--no-vd-system-decorations");
        if (s.AlwaysOnTop) a.Add("--always-on-top");
        if (s.ImePolicy is { } ime) a.Add($"--display-ime-policy={ime}");
        if (s.VideoCodec is { } codec) a.Add($"--video-codec={codec}");
        if (s.VideoBitRate is { } rate) a.Add($"--video-bit-rate={rate}");
        if (s.MaxFps is { } fps) a.Add($"--max-fps={fps}");

        a.Add($"--window-title={app.DisplayName}");
        if (app.Window is { } w)
        {
            void Add(string key, int? v) { if (v is { } n) a.Add($"--window-{key}={n.ToString(CultureInfo.InvariantCulture)}"); }
            Add("x", w.X);
            Add("y", w.Y);
            Add("width", w.Width);
            Add("height", w.Height);
        }

        a.AddRange(s.ExtraArgs);
        return a;
    }
}
