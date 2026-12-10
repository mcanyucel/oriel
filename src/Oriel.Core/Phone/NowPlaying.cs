// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text.RegularExpressions;

namespace Oriel.Core.Phone;

/// <summary>Android's PlaybackState.STATE_* values.</summary>
public enum PlaybackStatus
{
    None = 0,
    Stopped = 1,
    Paused = 2,
    Playing = 3,
    FastForwarding = 4,
    Rewinding = 5,
    Buffering = 6,
    Error = 7,
    Connecting = 8,
    SkippingToPrevious = 9,
    SkippingToNext = 10,
    SkippingToQueueItem = 11,
}

/// <summary>A media key for <c>cmd media_session dispatch</c>. Android sends it to the app it picks, as a headset button would.</summary>
public enum MediaKey
{
    Play,
    Pause,
    Next,
    Previous,
}

/// <summary>
/// One app's media session, from <c>dumpsys media_session</c>.
/// <paramref name="Description"/> is the raw <c>title, subtitle, description</c> text, which <see cref="Title"/>,
/// <see cref="Artist"/> and <see cref="Album"/> were split from.
/// </summary>
public sealed record MediaSessionInfo(
    string Package,
    PlaybackStatus Status,
    long PositionMs,
    double Speed,
    long UpdatedMs,
    long Actions,
    int MetadataSize,
    string Description,
    string Title,
    string? Artist,
    string? Album)
{
    // PlaybackState.ACTION_* bits.
    private const long ActionPause = 1 << 1;
    private const long ActionPlay = 1 << 2;
    private const long ActionSkipToPrevious = 1 << 4;
    private const long ActionSkipToNext = 1 << 5;
    private const long ActionPlayPause = 1 << 9;

    public bool IsPlaying => Status is PlaybackStatus.Playing or PlaybackStatus.Buffering
        or PlaybackStatus.FastForwarding or PlaybackStatus.Rewinding
        or PlaybackStatus.SkippingToNext or PlaybackStatus.SkippingToPrevious or PlaybackStatus.SkippingToQueueItem
        or PlaybackStatus.Connecting;

    public bool IsPaused => Status == PlaybackStatus.Paused;

    public bool CanPlayPause => (Actions & (ActionPlay | ActionPause | ActionPlayPause)) != 0;
    public bool CanSkipNext => (Actions & ActionSkipToNext) != 0;
    public bool CanSkipPrevious => (Actions & ActionSkipToPrevious) != 0;

    /// <summary>More than two ", " in the description: a comma in the title, artist or album makes the split a guess.</summary>
    public bool IsSplitAmbiguous => MediaParser.SplitParts(Description).Length > 3;
}

/// <summary>
/// What the phone is playing, as of <paramref name="PhoneUptimeMs"/> (the phone's elapsedRealtime) at <paramref name="Time"/>.
/// <paramref name="Details"/> come from the media helper when it is installed: exact fields, track length and album art.
/// </summary>
public sealed record NowPlaying(MediaSessionInfo Session, long PhoneUptimeMs, DateTimeOffset Time, MediaDetails? Details = null)
{
    public string Title => Details?.Title ?? Session.Title;
    public string? Artist => Details?.Artist ?? Session.Artist;
    public string? Album => Details is null ? Session.Album : Details.Album is { } a && a != Artist ? a : null;
    public TimeSpan? Duration => Details?.Duration;
    public byte[]? Art => Details?.Art;

    /// <summary>
    /// The playback position at <paramref name="now"/>. The session reports where it was at its last update
    /// (<c>updated</c>, in the phone's elapsedRealtime), so the time since then is added while playing.
    /// </summary>
    public TimeSpan PositionAt(DateTimeOffset now)
    {
        var ms = (double)Session.PositionMs;
        if (Session.Status == PlaybackStatus.Playing)
        {
            var sinceUpdate = PhoneUptimeMs - Session.UpdatedMs + (now - Time).TotalMilliseconds;
            ms += Math.Max(0, sinceUpdate) * Session.Speed;
        }
        return TimeSpan.FromMilliseconds(Math.Max(0, ms));
    }
}

/// <summary>
/// Parses <c>dumpsys media_session</c>. Every session has a <c>state=PlaybackState {...}</c> line and a
/// <c>metadata: size=N, description=title, subtitle, description</c> line (MediaMetadata.getDescription()); music apps
/// put the artist in the subtitle and the album in the description.
/// </summary>
public static partial class MediaParser
{
    public const string Separator = "===ORIEL===";

    /// <summary>
    /// One round trip: the phone's elapsedRealtime (<c>/proc/uptime</c> counts deep sleep too, as elapsedRealtime does),
    /// then the sessions without the event log that follows them (about half the output).
    /// </summary>
    public const string ShellCommand =
        "cat /proc/uptime; echo " + Separator + "; dumpsys media_session | sed '/^MediaSession events/q'";

    /// <summary>Parses <see cref="ShellCommand"/>'s output. Null when nothing is playing or paused.</summary>
    public static NowPlaying? ParseCombined(string output, DateTimeOffset time)
    {
        var parts = output.Split(Separator, 2);
        if (parts.Length < 2) return null;
        var uptime = Uptime().Match(parts[0]);
        if (!uptime.Success) return null;
        var uptimeMs = (long)(double.Parse(uptime.Groups[1].Value, CultureInfo.InvariantCulture) * 1000);
        return Pick(ParseSessions(parts[1]), ParseMediaButtonPackage(parts[1])) is { } s ? new NowPlaying(s, uptimeMs, time) : null;
    }

    /// <summary>
    /// The session to show: the one media keys go to (the media button session) while it plays, else any that plays,
    /// else a paused one (that one first again). Stopped sessions and ones without metadata don't count.
    /// </summary>
    public static MediaSessionInfo? Pick(IReadOnlyList<MediaSessionInfo> sessions, string? mediaButtonPackage)
    {
        var playing = sessions.Where(s => s.IsPlaying).ToList();
        var paused = sessions.Where(s => s.IsPaused).ToList();
        return playing.FirstOrDefault(s => s.Package == mediaButtonPackage) ?? playing.FirstOrDefault()
            ?? paused.FirstOrDefault(s => s.Package == mediaButtonPackage) ?? paused.FirstOrDefault();
    }

    /// <summary><c>Media button session is com.apple.android.music/tag/24 (userId=0)</c>: the app media keys go to.</summary>
    public static string? ParseMediaButtonPackage(string dump) =>
        MediaButton().Match(dump) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>Sessions from the per-user "Sessions Stack" lists, most recent first; ones without metadata are left out.</summary>
    public static IReadOnlyList<MediaSessionInfo> ParseSessions(string dump)
    {
        // The global priority session (often telecom's) is printed above the stacks, in the same format: skip it.
        var stack = dump.IndexOf("Sessions Stack", StringComparison.Ordinal);
        var text = stack >= 0 ? dump[stack..] : dump;
        var result = new List<MediaSessionInfo>();
        foreach (var block in SessionHeader().Split(text).Skip(1))
        {
            var package = Field(block, PackageLine());
            var state = PlaybackStateLine().Match(block);
            var metadata = MetadataLine().Match(block);
            if (package is null || !state.Success || !metadata.Success) continue;
            var description = metadata.Groups[2].Value.TrimEnd();

            var (title, artist, album) = SplitDescription(description, null, null);
            if (title is null) continue;
            result.Add(new MediaSessionInfo(
                package,
                (PlaybackStatus)int.Parse(state.Groups[1].Value, CultureInfo.InvariantCulture),
                long.Parse(state.Groups[2].Value, CultureInfo.InvariantCulture),
                double.Parse(state.Groups[3].Value, CultureInfo.InvariantCulture),
                long.Parse(state.Groups[4].Value, CultureInfo.InvariantCulture),
                long.Parse(state.Groups[5].Value, CultureInfo.InvariantCulture),
                int.Parse(metadata.Groups[1].Value, CultureInfo.InvariantCulture),
                description, title, artist, album));
        }
        return result;
    }

    /// <summary>
    /// Splits <c>title, subtitle, description</c> (MediaDescription.toString(), "null" for missing parts).
    /// A comma inside a part makes that ambiguous: <paramref name="knownTitle"/> and <paramref name="knownArtist"/>
    /// (from the app's media notification) settle it when they match; otherwise the extra parts go to the title.
    /// </summary>
    public static (string? Title, string? Artist, string? Album) SplitDescription(string description, string? knownTitle, string? knownArtist)
    {
        var parts = SplitParts(description);
        if (parts.Length < 3) return (NullIfMissing(description), null, null);

        string title, rest;
        if (parts.Length > 3 && knownTitle is { Length: > 0 } && description.StartsWith(knownTitle + ", ", StringComparison.Ordinal))
        {
            title = knownTitle;
            rest = description[(knownTitle.Length + 2)..];
        }
        else
        {
            title = string.Join(", ", parts[..^2]);
            rest = parts[^2] + ", " + parts[^1];
        }

        string artist, album;
        if (knownArtist is { Length: > 0 } && rest.StartsWith(knownArtist + ", ", StringComparison.Ordinal))
        {
            artist = knownArtist;
            album = rest[(knownArtist.Length + 2)..];
        }
        else if (rest.LastIndexOf(", ", StringComparison.Ordinal) is var i and >= 0)
        {
            artist = rest[..i];
            album = rest[(i + 2)..];
        }
        else
        {
            // The known title took a ", " that was really the artist's.
            (artist, album) = (rest, "null");
        }

        var t = NullIfMissing(title);
        var a = NullIfMissing(artist);
        var b = NullIfMissing(album);
        // Some apps repeat the artist (or the title) as the description; showing it twice adds nothing.
        if (b == a || b == t) b = null;
        return (t, a, b);
    }

    internal static string[] SplitParts(string description) => description.Split(", ");

    // ------------------------------------------------------------ the media notification, for ambiguous splits

    /// <summary>
    /// The media notification's title and text for <paramref name="package"/>. Only asked for when a description is
    /// ambiguous (<see cref="MediaSessionInfo.IsSplitAmbiguous"/>): the full notification dump is over a megabyte,
    /// so the phone filters it down to the lines of that app's records.
    /// </summary>
    public static string NotificationCommand(string package)
    {
        CheckedPackage(package);
        return $"dumpsys notification --noredact | grep -A150 'pkg={package} ' | grep -E 'NotificationRecord\\(|android\\.(title|text|template)='";
    }

    /// <summary>Parses <see cref="NotificationCommand"/>'s output: the first MediaStyle notification of <paramref name="package"/>.</summary>
    public static (string? Title, string? Text) ParseNotification(string output, string package)
    {
        string? title = null, text = null;
        var inRecord = false;
        var isMedia = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Contains("NotificationRecord(", StringComparison.Ordinal))
            {
                if (inRecord && isMedia && title is not null) break;
                inRecord = line.Contains($"pkg={package} ", StringComparison.Ordinal);
                isMedia = false;
                title = text = null;
            }
            else if (inRecord && NotificationExtra().Match(line) is { Success: true } m)
            {
                var value = m.Groups[2].Value;
                switch (m.Groups[1].Value)
                {
                    case "title": title = NullIfMissing(value); break;
                    case "text": text = NullIfMissing(value); break;
                    case "template": isMedia = value.Contains("MediaStyle", StringComparison.Ordinal); break;
                }
            }
        }
        return inRecord && isMedia ? (title, text) : (null, null);
    }

    public static string DispatchCommand(MediaKey key) => "cmd media_session dispatch " + key switch
    {
        MediaKey.Play => "play",
        MediaKey.Pause => "pause",
        MediaKey.Next => "next",
        MediaKey.Previous => "previous",
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    /// <summary>Guards package names that go into shell commands.</summary>
    public static string CheckedPackage(string package) =>
        PackageName().IsMatch(package) ? package : throw new ArgumentException($"Not a package name: {package}", nameof(package));

    private static string? NullIfMissing(string s) => s is "null" or "" ? null : s;

    private static string? Field(string block, Regex regex) =>
        regex.Match(block) is { Success: true } m ? m.Groups[1].Value.TrimEnd() : null;

    [GeneratedRegex(@"^\s*([\d.]+)")]
    private static partial Regex Uptime();

    [GeneratedRegex(@"Media button session is ([\w.]+)/")]
    private static partial Regex MediaButton();

    // "    <tag> <package>/<tag>/<id> (userId=0)": a session's first line.
    [GeneratedRegex(@"^.*\(userId=\d+\)[ \t]*\r?$", RegexOptions.Multiline)]
    private static partial Regex SessionHeader();

    [GeneratedRegex(@"^\s*package=([\w.]+)\s*$", RegexOptions.Multiline)]
    private static partial Regex PackageLine();

    // Android 13+ prints "state=PLAYING(3)", older versions "state=3".
    [GeneratedRegex(@"state=PlaybackState \{state=(?:\w+\()?(\d+)\)?, position=(-?\d+),.*?speed=(-?[\d.]+), updated=(\d+), actions=(\d+)")]
    private static partial Regex PlaybackStateLine();

    [GeneratedRegex(@"^\s*metadata: size=(\d+), description=(.*)$", RegexOptions.Multiline)]
    private static partial Regex MetadataLine();

    [GeneratedRegex(@"^android\.(title|text|template)=\w+ \((.*)\)$")]
    private static partial Regex NotificationExtra();

    [GeneratedRegex(@"^[A-Za-z][\w]*(\.[A-Za-z][\w]*)+$")]
    private static partial Regex PackageName();
}
