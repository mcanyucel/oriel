// SPDX-License-Identifier: GPL-3.0-or-later
using Oriel.Core.Phone;

namespace Oriel.Core.Tests;

public class MediaTests
{
    // Trimmed from a Galaxy S23 Ultra (Android 17): telecom's global priority session, then the stack.
    private const string Dump = """
        MEDIA SESSION SERVICE (dumpsys media_session)

        Global priority session is com.android.server.telecom/HeadsetMediaButton/1 (userId=0)
          HeadsetMediaButton com.android.server.telecom/HeadsetMediaButton/1 (userId=0)
            ownerPid=3733, ownerUid=1000, userId=0
            package=com.android.server.telecom
            active=false
            state=PlaybackState {state=PLAYING(3), position=0, buffered position=0, speed=1.0, updated=1, actions=0, custom actions=[], active item id=-1, error=null}
            metadata: size=1, description=Call, null, null
        User Records:
        Record for full_user=0
          Media button session is com.apple.android.music/androidx.media3.session.id.com.apple.android.music/24 (userId=0)
          Sessions Stack - have 3 sessions:
            androidx.media3.session.id.com.apple.android.music com.apple.android.music/androidx.media3.session.id.com.apple.android.music/24 (userId=0)
              SUMMARY: package=com.apple.android.music, uid=10409, controllers=16, active=true
              package=com.apple.android.music
              active=true
              state=PlaybackState {state=PLAYING(3), position=0, buffered position=0, speed=1.0, updated=244581744, actions=7340027, custom actions=[Action:mName='Karıştır, mIcon=1, mExtras=Bundle[EMPTY_PARCEL]], active item id=0, error=null}
              metadata: size=44, description=Pulled Under at 2000 Metres a Second (Remastered), Anathema, A Natural Disaster (Remastered)
            YouTube playerlib com.google.android.apps.youtube.music/YouTube playerlib/22 (userId=0)
              package=com.google.android.apps.youtube.music
              active=true
              state=PlaybackState {state=PAUSED(2), position=61000, buffered position=0, speed=1.0, updated=241584777, actions=241335, custom actions=[], active item id=-1, error=null}
              metadata: size=9, description=PLEVNE MARŞI - OSMAN PAŞA (Sözleri/Lyrics) | TUNA NEHRİ AKMAM DİYOR, Müzik Sözlükleri, Müzik Sözlükleri
            media-session com.finch.finch/media-session/23 (userId=0)
              package=com.finch.finch
              active=false
              state=PlaybackState {state=NONE(0), position=0, buffered position=0, speed=1.0, updated=240406124, actions=3669711, custom actions=[], active item id=-1, error=null}
              metadata: null
        isAppCastingOn:false
        MediaSession events
        """;

    [Fact]
    public void Parses_the_session_stack_and_skips_the_global_priority_session()
    {
        var sessions = MediaParser.ParseSessions(Dump.ReplaceLineEndings("\r\n"));

        Assert.Equal(["com.apple.android.music", "com.google.android.apps.youtube.music"], sessions.Select(s => s.Package));
        var apple = sessions[0];
        Assert.Equal(PlaybackStatus.Playing, apple.Status);
        Assert.Equal(244581744, apple.UpdatedMs);
        Assert.Equal(44, apple.MetadataSize);
        Assert.Equal("Pulled Under at 2000 Metres a Second (Remastered)", apple.Title);
        Assert.Equal("Anathema", apple.Artist);
        Assert.Equal("A Natural Disaster (Remastered)", apple.Album);
        Assert.True(apple.CanSkipNext && apple.CanSkipPrevious && apple.CanPlayPause);

        var youtube = sessions[1];
        Assert.Equal(PlaybackStatus.Paused, youtube.Status);
        Assert.Equal(61000, youtube.PositionMs);
        Assert.Equal("Müzik Sözlükleri", youtube.Artist);
        Assert.Null(youtube.Album);   // repeats the artist
        Assert.Equal("com.apple.android.music", MediaParser.ParseMediaButtonPackage(Dump));
    }

    [Fact]
    public void Older_androids_print_the_state_as_a_number()
    {
        var sessions = MediaParser.ParseSessions("""
            Sessions Stack - have 1 sessions:
              tag com.spotify.music/tag (userId=0)
                package=com.spotify.music
                state=PlaybackState {state=2, position=1500, buffered position=0, speed=0.0, updated=10, actions=566, custom actions=[], active item id=3, error=null}
                metadata: size=12, description=Song, Artist, Album
            """);
        Assert.Equal(PlaybackStatus.Paused, Assert.Single(sessions).Status);
    }

    [Fact]
    public void Picks_the_playing_session_media_keys_go_to()
    {
        static MediaSessionInfo S(string package, PlaybackStatus status) =>
            new(package, status, 0, 1, 0, 0, 1, "t, a, b", "t", "a", "b");
        var pausedA = S("a", PlaybackStatus.Paused);
        var playingB = S("b", PlaybackStatus.Playing);
        var playingC = S("c", PlaybackStatus.Playing);
        var stoppedD = S("d", PlaybackStatus.Stopped);

        Assert.Same(playingC, MediaParser.Pick([pausedA, playingB, playingC], "c"));
        Assert.Same(playingB, MediaParser.Pick([pausedA, playingB, playingC], "a"));   // playing beats the paused button session
        Assert.Same(pausedA, MediaParser.Pick([stoppedD, pausedA], "d"));
        Assert.Null(MediaParser.Pick([stoppedD], "d"));
    }

    [Fact]
    public void Combined_output_gives_a_live_position()
    {
        var output = "244611.87 1040063.30\n" + MediaParser.Separator + "\n" + Dump;
        var time = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var now = MediaParser.ParseCombined(output, time)!;

        Assert.Equal("com.apple.android.music", now.Session.Package);
        Assert.Equal(244611870, now.PhoneUptimeMs);
        // Updated 30.126 s before the poll, then 2 s later on the PC's clock.
        Assert.Equal(32126, now.PositionAt(time.AddSeconds(2)).TotalMilliseconds, 0);
    }

    [Theory]
    [InlineData("Song, Artist, Album", null, null, "Song", "Artist", "Album")]
    [InlineData("Song, null, null", null, null, "Song", null, null)]
    [InlineData("Hello, Goodbye, The Beatles, Magical Mystery Tour", null, null, "Hello, Goodbye", "The Beatles", "Magical Mystery Tour")]
    [InlineData("September, Earth, Wind & Fire, The Best Of", "September", "Earth, Wind & Fire", "September", "Earth, Wind & Fire", "The Best Of")]
    [InlineData("A, B, C, D", "A, B, C", null, "A, B, C", "D", null)]
    public void Splits_title_artist_album(string description, string? knownTitle, string? knownArtist, string? title, string? artist, string? album)
    {
        Assert.Equal((title, artist, album), MediaParser.SplitDescription(description, knownTitle, knownArtist));
    }

    [Fact]
    public void Reads_the_media_notification_of_the_package()
    {
        var output = """
                NotificationRecord(0x01: pkg=com.apple.android.music user=UserHandle{0} id=7 tag=null importance=2 key=0|x: Notification(channel=downloads))
                        android.title=String (Downloading)
                        android.template=String (android.app.Notification$BigTextStyle)
                        android.text=String (3 songs)
                NotificationRecord(0x02: pkg=com.apple.android.music user=UserHandle{0} id=1001 tag=null importance=2 key=0|y: Notification(channel=default_channel_id))
                        android.title=String (September)
                        android.template=String (android.app.Notification$MediaStyle)
                        android.text=String (Earth, Wind & Fire)
                NotificationRecord(0x03: pkg=com.whatsapp user=UserHandle{0} id=1 tag=null importance=4 key=0|z: Notification(channel=msg))
                        android.title=String (Someone)
            """;
        Assert.Equal(("September", "Earth, Wind & Fire"), MediaParser.ParseNotification(output, "com.apple.android.music"));
        Assert.Equal(((string?)null, (string?)null), MediaParser.ParseNotification(output, "com.whatsapp"));
    }

    [Fact]
    public void Shell_commands_only_take_package_names()
    {
        Assert.Throws<ArgumentException>(() => MediaParser.NotificationCommand("x; rm -rf /"));
        Assert.Equal("cmd media_session dispatch next", MediaParser.DispatchCommand(MediaKey.Next));
    }

    [Fact]
    public void Parses_the_helper_output()
    {
        var art = Convert.ToBase64String([0xFF, 0xD8, 0xFF]);
        var details = MediaHelper.Parse($"version=1\npackage=com.apple.android.music\ntitle=Morphine Child\nartist=Savatage\n" +
                                        $"album=Poets and Madmen (2011 Edition)\nduration=612647\nart={art}\nend\n")!;
        Assert.Equal("Morphine Child", details.Title);
        Assert.Equal(TimeSpan.FromMilliseconds(612647), details.Duration);
        Assert.Equal([0xFF, 0xD8, 0xFF], details.Art);

        Assert.Null(MediaHelper.Parse("version=1\nend\n"));
        Assert.Throws<InvalidOperationException>(() => MediaHelper.Parse("version=1\nerror=java.lang.SecurityException: nope\nend\n"));
    }

    [Fact]
    public void The_helper_dex_is_embedded()
    {
        Assert.Equal(64, MediaHelper.DexHash.Length);
    }

    [Fact]
    public void Details_win_over_the_dumpsys_split()
    {
        var session = new MediaSessionInfo("p", PlaybackStatus.Playing, 0, 1, 0, 0, 1, "A, B, C, D", "A, B", "C", "D");
        var now = new NowPlaying(session, 0, DateTimeOffset.Now, new MediaDetails("p", "A", "B, C", "D", TimeSpan.FromMinutes(3), null));
        Assert.Equal(("A", "B, C", "D"), (now.Title, now.Artist, now.Album));
        Assert.Equal(TimeSpan.FromMinutes(3), now.Duration);
    }
}
