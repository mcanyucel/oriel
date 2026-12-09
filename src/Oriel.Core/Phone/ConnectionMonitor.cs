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
    private bool _manualAttempt = true;

    public ConnectionMonitor(Func<OrielConfig> config, PhoneConnector connector, AdbClient adb, OrielLog log)
    {
        _config = config;
        _connector = connector;
        _adb = adb;
        _log = log;
        _connector.Connected += OnConnected;
    }

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan RetryInterval { get; init; } = TimeSpan.FromSeconds(15);

    public PhoneState State { get; private set; } = PhoneState.Connecting;
    public ConnectResult? Connection { get; private set; }
    public string? Model { get; private set; }
    public PhoneHealth? Health { get; private set; }
    public string? LastError { get; private set; }

    public event Action? Changed;

    public void Start() => _ = Task.Run(LoopAsync);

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

    public void Dispose()
    {
        _cts.Cancel();
        _connector.Connected -= OnConnected;
    }

    private void OnConnected(ConnectResult result)
    {
        var changedPhone = Connection?.Serial != result.Serial;
        if (changedPhone) Model = null;
        Connection = result;
        LastError = null;
        if (State != PhoneState.Connected) _log.Info($"Phone connected ({result.Serial})");
        State = PhoneState.Connected;
        if (changedPhone) Kick(manual: false);
        Changed?.Invoke();
    }

    private void SetDisconnected(string? error)
    {
        State = PhoneState.Disconnected;
        Connection = null;
        Health = null;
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
