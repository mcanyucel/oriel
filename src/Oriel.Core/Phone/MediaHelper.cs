// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;
using Oriel.Core.Adb;

namespace Oriel.Core.Phone;

public enum MediaHelperState
{
    /// <summary>Not checked yet (no phone, or just connected).</summary>
    Unknown,
    NotInstalled,
    Installed,
}

/// <summary>What the helper reads from the app's session: what <c>dumpsys</c> leaves out.</summary>
/// <param name="Art">The album art as JPEG, at most <see cref="MediaHelper.ArtSize"/> pixels on its long side.</param>
public sealed record MediaDetails(string Package, string? Title, string? Artist, string? Album, TimeSpan? Duration, byte[]? Art);

/// <summary>
/// The optional media helper (phone-helper/, built into oriel-media.dex): a few kilobytes of Java that Oriel pushes
/// to /data/local/tmp and runs with app_process as the shell user, as scrcpy runs its server. It reads the album art,
/// the track length and exact title, artist and album through the media session API. Nothing is pushed until the
/// person asks for it (Install media helper); Remove takes it off the phone again.
/// </summary>
public sealed class MediaHelper(AdbClient adb)
{
    public const string RemotePath = "/data/local/tmp/oriel-media.dex";
    public const int ArtSize = 192;
    private const string ResourceName = "oriel-media.dex";

    private static readonly Lazy<byte[]> Dex = new(() =>
    {
        using var stream = typeof(MediaHelper).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"{ResourceName} is not embedded in Oriel.Core");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    });

    /// <summary>The embedded dex's SHA-256, lowercase hex, as toybox's sha256sum prints it.</summary>
    public static string DexHash { get; } = Convert.ToHexStringLower(SHA256.HashData(Dex.Value));

    /// <summary>
    /// Installed (this build's dex), NotInstalled, or <paramref name="outdated"/>: an older Oriel's dex is there,
    /// which the person already agreed to, so the caller can replace it.
    /// </summary>
    public async Task<(MediaHelperState State, bool Outdated)> CheckAsync(string serial, CancellationToken ct = default)
    {
        var r = await adb.ShellAsync(serial, $"[ -f {RemotePath} ] && sha256sum {RemotePath} || echo missing",
            TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        var output = r.Output.Trim();
        if (output == "missing" || output.Length == 0) return (MediaHelperState.NotInstalled, false);
        var hash = output.Split(' ', 2)[0];
        return (MediaHelperState.Installed, !string.Equals(hash, DexHash, StringComparison.OrdinalIgnoreCase));
    }

    public async Task InstallAsync(string serial, CancellationToken ct = default)
    {
        var local = Path.Combine(Path.GetTempPath(), $"oriel-media-{Environment.ProcessId}.dex");
        await File.WriteAllBytesAsync(local, Dex.Value, ct).ConfigureAwait(false);
        try
        {
            var r = await adb.RunAsync(["-s", serial, "push", local, RemotePath], TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
            if (r.ExitCode != 0) throw new InvalidOperationException($"adb push failed: {r.Output}");
        }
        finally
        {
            try { File.Delete(local); }
            catch (IOException) { }
        }
    }

    public Task RemoveAsync(string serial, CancellationToken ct = default) =>
        adb.ShellAsync(serial, $"rm -f {RemotePath}", TimeSpan.FromSeconds(5), ct);

    /// <summary>The details of <paramref name="package"/>'s session; null when it has none. Throws when the helper fails.</summary>
    public async Task<MediaDetails?> FetchAsync(string serial, string package, CancellationToken ct = default)
    {
        var command = $"CLASSPATH={RemotePath} app_process / oriel.Media {MediaParser.CheckedPackage(package)} {ArtSize}";
        var r = await adb.ShellAsync(serial, command, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        return Parse(r.Output);
    }

    /// <summary>The helper's <c>key=value</c> lines, ending in <c>end</c>.</summary>
    public static MediaDetails? Parse(string output)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var i = line.IndexOf('=');
            if (i > 0) values[line[..i]] = line[(i + 1)..];
        }
        if (values.TryGetValue("error", out var error)) throw new InvalidOperationException($"Media helper: {error}");
        if (!values.TryGetValue("package", out var package)) return null;

        TimeSpan? duration = values.TryGetValue("duration", out var d) && long.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out var ms)
            ? TimeSpan.FromMilliseconds(ms) : null;
        byte[]? art = null;
        if (values.TryGetValue("art", out var b64))
        {
            try { art = Convert.FromBase64String(b64); }
            catch (FormatException) { }
        }
        return new MediaDetails(package, values.GetValueOrDefault("title"), values.GetValueOrDefault("artist"),
            values.GetValueOrDefault("album"), duration, art);
    }
}
