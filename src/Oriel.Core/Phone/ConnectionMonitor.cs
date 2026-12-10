// SPDX-License-Identifier: GPL-3.0-or-later
using Oriel.Core.Adb;
using Oriel.Core.Config;

namespace Oriel.Core.Phone;

public enum PhoneState
{
    NotConfigured,
    Connecting,
    Connected,
    Disconnected,
}

/// <summary>
/// Keeps the phone connected in the background. While connected it polls health every <see cref="PollInterval"/>
/// (which doubles as the liveness check); after a drop it reconnects every <see cref="RetryInterval"/>.
/// A second loop polls what's playing (<see cref="NowPlaying"/>), more often so track changes show up quickly.
/// Events are raised on background threads.
/// </summary>
public sealed class ConnectionMonitor : IDisposable
{
    private readonly Func<OrielConfig> _config;
    private readonly PhoneConnector _connector;
    private readonly AdbClient _adb;
    private readonly OrielLog _log;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _kick = new(0, 1);
    private readonly SemaphoreSlim _mediaKick = new(0, 1);
    // The media notification's (title, text) for the last ambiguous description, keyed by package + description.
    private (string Key, string? Title, string? Text)? _notificationHint;
    private readonly MediaHelper _helper;
    // The media helper's answer for the current track, keyed like _notificationHint.
    private (string Key, MediaDetails? Details)? _details;
    private bool _manualAttempt = true;

    public ConnectionMonitor(Func<OrielConfig> config, PhoneConnector connector, AdbClient adb, OrielLog log)
    {
        _config = config;
        _connector = connector;
        _adb = adb;
        _log = log;
        _helper = new MediaHelper(adb);
        _connector.Connected += OnConnected;
    }

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan RetryInterval { get; init; } = TimeSpan.FromSeconds(15);
    /// <summary>While something is playing or paused; <see cref="MediaIdleInterval"/> otherwise.</summary>
    public TimeSpan MediaPollInterval { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan MediaIdleInterval { get; init; } = TimeSpan.FromSeconds(10);

    public PhoneState State { get; private set; } = PhoneState.Connecting;
    public ConnectResult? Connection { get; private set; }
    public string? Model { get; private set; }
    public PhoneHealth? Health { get; private set; }
    public NowPlaying? NowPlaying { get; private set; }
    /// <summary>Whether the phone has the media helper (album art, track length). Only the person installs it.</summary>
    public MediaHelperState MediaHelperState { get; private set; }
    public string? LastError { get; private set; }

    public event Action? Changed;

    public void Start()
    {
        _ = Task.Run(LoopAsync);
        _ = Task.Run(MediaLoopAsync);
    }

    /// <summary>Check or reconnect now instead of at the next tick.</summary>
    public void Kick(bool manual = true)
    {
        if (manual) _manualAttempt = true;
        try { _kick.Release(); }
        catch (SemaphoreFullException) { }
    }

    /// <summary>Drops every wireless adb connection (not the adb server, which Android Studio shares), then reconnects.</summary>
    public async Task ResetAsync()
    {
        _log.Info("Disconnecting all wireless adb connections");
        await _adb.DisconnectAsync().ConfigureAwait(false);
        SetDisconnected(null);
        Kick();
    }

    /// <summary>
    /// Wakes the phone if it is asleep, so black app windows render again (see <see cref="AdbClient.WakeIfAsleepAsync"/>).
    /// <paramref name="keepPanelOff"/>: an open window was launched with "turn screen off", so keep the phone's screen dark.
    /// </summary>
    public async Task<bool> WakeAsync(bool keepPanelOff)
    {
        if (Connection is not { } c) return false;
        var woke = await _adb.WakeIfAsleepAsync(c.Serial, keepPanelOff).ConfigureAwait(false);
        if (woke) _log.Info(keepPanelOff ? "Woke the phone (its screen kept off)" : "Woke the phone");
        Kick(manual: false);
        return woke;
    }

    /// <summary>Sends a media key to the phone (to the app Android picks, as a headset button would), then refreshes what's playing.</summary>
    public async Task SendMediaKeyAsync(MediaKey key)
    {
        if (Connection is not { } c) return;
        await _adb.ShellAsync(c.Serial, MediaParser.DispatchCommand(key), TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        // Apps take a moment to switch tracks and publish the new state.
        await Task.Delay(400).ConfigureAwait(false);
        KickMedia();
    }

    /// <summary>Pushes the media helper to the phone (the person clicked Install media helper).</summary>
    public async Task InstallMediaHelperAsync()
    {
        if (Connection is not { } c) return;
        await _helper.InstallAsync(c.Serial).ConfigureAwait(false);
        _log.Info($"Installed the media helper on the phone ({MediaHelper.RemotePath})");
        MediaHelperState = MediaHelperState.Installed;
        _details = null;
        Changed?.Invoke();
        KickMedia();
    }

    public async Task RemoveMediaHelperAsync()
    {
        if (Connection is not { } c) return;
        await _helper.RemoveAsync(c.Serial).ConfigureAwait(false);
        _log.Info("Removed the media helper from the phone");
        MediaHelperState = MediaHelperState.NotInstalled;
        _details = null;
        if (NowPlaying is { } n) NowPlaying = n with { Details = null };
        Changed?.Invoke();
    }

    private void KickMedia()
    {
        try { _mediaKick.Release(); }
        catch (SemaphoreFullException) { }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _connector.Connected -= OnConnected;
    }

    private void OnConnected(ConnectResult result)
    {
        var changedPhone = Connection?.Serial != result.Serial;
        if (changedPhone)
        {
            Model = null;
            NowPlaying = null;
            MediaHelperState = MediaHelperState.Unknown;
            _details = null;
        }
        Connection = result;
        LastError = null;
        if (State != PhoneState.Connected) _log.Info($"Phone connected ({result.Serial})");
        State = PhoneState.Connected;
        if (changedPhone)
        {
            Kick(manual: false);
            KickMedia();
        }
        Changed?.Invoke();
    }

    private void SetDisconnected(string? error)
    {
        State = PhoneState.Disconnected;
        Connection = null;
        Health = null;
        NowPlaying = null;
        LastError = error;
        Changed?.Invoke();
    }

    private async Task LoopAsync()
    {
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            var wait = RetryInterval;
            try
            {
                var device = _config().Device;
                if (!device.IsConfigured)
                {
                    if (State != PhoneState.NotConfigured) { State = PhoneState.NotConfigured; Changed?.Invoke(); }
                }
                else if (State == PhoneState.Connected && Connection is { } c)
                {
                    wait = PollInterval;
                    await PollAsync(c, ct).ConfigureAwait(false);
                    if (State != PhoneState.Connected) wait = TimeSpan.Zero;   // dropped: reconnect right away
                }
                else
                {
                    if (_manualAttempt || State == PhoneState.NotConfigured)
                    {
                        State = PhoneState.Connecting;
                        Changed?.Invoke();
                    }
                    _manualAttempt = false;
                    try
                    {
                        await _connector.ConnectAsync(device, ct).ConfigureAwait(false);   // → OnConnected
                        wait = TimeSpan.Zero;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        SetDisconnected(e.Message);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                _log.Info($"Monitor error: {e.Message}");
            }

            try
            {
                if (wait > TimeSpan.Zero) await _kick.WaitAsync(wait, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task MediaLoopAsync()
    {
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (State == PhoneState.Connected && Connection is { } c) await PollMediaAsync(c, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Connection drops are the health loop's to notice and report.
            }

            try
            {
                await _mediaKick.WaitAsync(NowPlaying is null ? MediaIdleInterval : MediaPollInterval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task PollMediaAsync(ConnectResult c, CancellationToken ct)
    {
        NowPlaying? now = null;
        try
        {
            if (MediaHelperState == MediaHelperState.Unknown) await CheckHelperAsync(c, ct).ConfigureAwait(false);
            var r = await _adb.ShellAsync(c.Serial, MediaParser.ShellCommand, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
            if (r.ExitCode != 0) return;
            now = MediaParser.ParseCombined(r.Output, DateTimeOffset.Now);
            if (now is { } n)
            {
                // The helper reads the exact fields, so it also settles commas; without it, ask the notification.
                if (MediaHelperState == MediaHelperState.Installed)
                    now = n with { Details = await DetailsAsync(c, n.Session, ct).ConfigureAwait(false) };
                else if (n.Session.IsSplitAmbiguous)
                    now = n with { Session = await ResolveSplitAsync(c, n.Session, ct).ConfigureAwait(false) };
            }
        }
        catch (TimeoutException)
        {
            return;
        }

        if (Connection?.Serial != c.Serial) return;   // dropped or replaced meanwhile
        // Each poll has a new timestamp: only a change in the session itself is news.
        var changed = now?.Session != NowPlaying?.Session || now?.Details != NowPlaying?.Details;
        NowPlaying = now;
        if (changed) Changed?.Invoke();
    }

    private async Task CheckHelperAsync(ConnectResult c, CancellationToken ct)
    {
        var (state, outdated) = await _helper.CheckAsync(c.Serial, ct).ConfigureAwait(false);
        if (outdated)
        {
            // Installed with the person's OK by an older Oriel: bring it up to date.
            await _helper.InstallAsync(c.Serial, ct).ConfigureAwait(false);
            _log.Info("Updated the media helper on the phone");
        }
        MediaHelperState = state;
        Changed?.Invoke();
    }

    /// <summary>
    /// Runs the helper once per track (about 0.3 s), keyed by the metadata line, whose size grows when an app adds
    /// the art after the title. A failure is logged once per track and the tile carries on without art.
    /// </summary>
    private async Task<MediaDetails?> DetailsAsync(ConnectResult c, MediaSessionInfo s, CancellationToken ct)
    {
        var key = $"{s.Package}\n{s.MetadataSize}\n{s.Description}";
        if (_details is { } cached && cached.Key == key) return cached.Details;
        MediaDetails? details = null;
        try
        {
            details = await _helper.FetchAsync(c.Serial, s.Package, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException e)
        {
            _log.Info(e.Message);
        }
        _details = (key, details);
        return details;
    }

    /// <summary>A comma inside the title or artist: ask the app's media notification, once per track.</summary>
    private async Task<MediaSessionInfo> ResolveSplitAsync(ConnectResult c, MediaSessionInfo s, CancellationToken ct)
    {
        var key = s.Package + "\n" + s.Description;
        if (_notificationHint?.Key != key)
        {
            var r = await _adb.ShellAsync(c.Serial, MediaParser.NotificationCommand(s.Package), TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
            var (title, text) = MediaParser.ParseNotification(r.Output, s.Package);
            _notificationHint = (key, title, text);
        }
        var hint = _notificationHint.Value;
        var (t, a, b) = MediaParser.SplitDescription(s.Description, hint.Title, hint.Text);
        return s with { Title = t ?? s.Title, Artist = a, Album = b };
    }

    private async Task PollAsync(ConnectResult c, CancellationToken ct)
    {
        if (Model is null)
        {
            try { Model = await _adb.GetPropAsync(c.Serial, "ro.product.model", ct).ConfigureAwait(false); }
            catch (TimeoutException) { }
        }

        try
        {
            var r = await _adb.ShellAsync(c.Serial, HealthParser.ShellCommand, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            if (r.ExitCode == 0)
            {
                Health = HealthParser.ParseCombined(r.Output, DateTimeOffset.Now);
                Changed?.Invoke();
                return;
            }
        }
        catch (TimeoutException) { }

        if (!await _adb.IsAliveAsync(c.Serial, ct).ConfigureAwait(false))
        {
            _log.Info($"Lost connection to the phone ({c.Serial})");
            SetDisconnected("Connection lost. Reconnecting…");
        }
    }
}
