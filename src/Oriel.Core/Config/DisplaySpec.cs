// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text.RegularExpressions;

namespace Oriel.Core.Config;

/// <summary>A <c>--new-display</c> value: <c>WxH/DPI</c> (DPI optional).</summary>
public sealed partial record DisplaySpec(int Width, int Height, int? Dpi)
{
    public static DisplaySpec? TryParse(string? text)
    {
        var m = Pattern().Match(text?.Trim() ?? "");
        if (!m.Success) return null;
        int Int(Group g) => int.Parse(g.Value, CultureInfo.InvariantCulture);
        return new DisplaySpec(Int(m.Groups[1]), Int(m.Groups[2]), m.Groups[3].Success ? Int(m.Groups[3]) : null);
    }

    /// <summary>Android lays apps out in px × 160 / dpi density-independent pixels.</summary>
    public string DescribeLayout()
    {
        if (Dpi is not { } dpi || dpi <= 0) return "DPI chosen by the phone";
        var w = (int)Math.Round(Width * 160.0 / dpi);
        var h = (int)Math.Round(Height * 160.0 / dpi);
        var kind = Math.Min(w, h) >= 600 ? "tablet layout" : "phone layout";
        return $"{w} × {h} dp, {kind}";
    }

    [GeneratedRegex(@"^(\d{2,5})x(\d{2,5})(?:/(\d{2,4}))?$")]
    private static partial Regex Pattern();
}
