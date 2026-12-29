// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Oriel.Core.Adb;
using Oriel.Core.Config;
using Oriel.Core.Phone;

namespace Oriel.Core.Sessions;

public sealed class ScrcpyFailedException(int exitCode, string tail)
    : Exception($"scrcpy exited with code {exitCode}." + (tail.Length > 0 ? $"\n\n{tail}" : ""))
{
    public int ExitCode { get; } = exitCode;
}

/// <summary>
/// Starts and tracks app windows. Each session runs launch.ps1's loop: connect → wake the phone → scrcpy;
/// when scrcpy exits because the device disconnected (code 2) after running a while, keep reconnecting for
/// <see cref="ReconnectWindow"/> and reopen the window when the phone is back.
/// </summary>
public sealed partial class SessionManager(
    Func<OrielConfig> config,
    ToolPaths tools,
    PhoneConnector connector,
    AdbClient adb,
    OrielLog log)
{
    private readonly List<ScrcpySession> _sessions = [];
    private readonly Lock _lock = new();

    public TimeSpan ReconnectWindow { get; init; } = TimeSpan.FromMinutes(15);

    public event Action<ScrcpySession>? SessionAdded;
    public event Action<ScrcpySession>? SessionChanged;
    public event Action<ScrcpySession>? SessionRemoved;

    public IReadOnlyList<ScrcpySession> Sessions
    {
        get { lock (_lock) return [.. _sessions]; }
    }

    public bool HasActiveSessions => Sessions.Any(s => s.IsActive);

    public ScrcpySession? FindActive(string profileId) =>
        Sessions.FirstOrDefault(s => s.IsActive && string.Equals(s.Profile.Id, profileId, StringComparison.OrdinalIgnoreCase));

    public ScrcpySession Launch(AppProfile profile)
    {
        var session = new ScrcpySession(profile, Path.Combine(log.LogDirectory, SafeFileName(profile.Id) + ".log"));
        session.Changed += s => SessionChanged?.Invoke(s);
        lock (_lock) _sessions.Add(session);
        SessionAdded?.Invoke(session);
        session.Run = Task.Run(() => RunAsync(session));
        return session;
    }

    /// <summary>Closes the window (gracefully if possible) and stops reconnecting.</summary>
    public async Task StopAsync(ScrcpySession session)
    {
        session.StopRequested = true;
        await session.Cancellation.CancelAsync().ConfigureAwait(false);
        if (session.Process is { } p) await CloseAsync(p).ConfigureAwait(false);
        // Let the session finish its cleanup (putting a still-locked phone back to sleep) before returning,
        // so quitting the app right after doesn't cut it short.
        if (session.Run is { } run) await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
    }

    public Task StopAllAsync() => Task.WhenAll(Sessions.Where(s => s.IsActive).Select(StopAsync));

    /// <summary>Removes a finished (failed) session from the list.</summary>
    public void Dismiss(ScrcpySession session)
    {
        if (session.IsActive) return;
        bool removed;
        lock (_lock) removed = _sessions.Remove(session);
        if (removed) SessionRemoved?.Invoke(session);
    }

    private async Task RunAsync(ScrcpySession session)
    {
        var app = session.Profile;
        var ct = session.Cancellation.Token;
        string? serial = null;
        DateTimeOffset? deadline = null;   // set when a running session drops; retry until then
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var cfg = config();
                if (deadline is { } d) session.SetState(SessionState.Reconnecting, $"Waiting for the phone until {d:HH:mm}", d);
                else session.SetState(SessionState.Connecting, "Connecting to the phone");

                ConnectResult connection;
                try
                {
                    connection = await connector.ConnectAsync(cfg.Device, ct).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException && deadline is { } dl && DateTimeOffset.Now < dl)
                {
                    log.Info($"'{app.Id}': phone not back yet; retrying in 10 s (until {dl:HH:mm})");
                    await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                    continue;
                }

                serial = connection.Serial;
                await adb.WakeAsync(serial, ct).ConfigureAwait(false);   // virtual displays stay black while the phone sleeps
                IReadOnlyList<string> args = ScrcpyArgs.Build(app, EffectiveSettings.Resolve(app, cfg.Defaults), serial);
                if (ScrcpyPorts.FindArgument() is { } port)
                {
                    log.Info("scrcpy's default ports are blocked (WSL can reserve them); using others");
                    args = [port, .. args];   // first, so a --port in extraArgs still wins
                }
                log.Info($"Launching '{app.Id}': scrcpy {string.Join(' ', args)}");

                var started = DateTimeOffset.Now;
                var code = await RunScrcpyAsync(session, args).ConfigureAwait(false);
                var ran = DateTimeOffset.Now - started;
                log.Info($"'{app.Id}' exited with code {code} after {(int)ran.TotalSeconds} s");

                // scrcpy exit codes: 0 = closed normally, 1 = failed to start, 2 = device disconnected.
                if (session.StopRequested || code == 0) break;
                if (code == 2 && ran >= TimeSpan.FromSeconds(10))
                {
                    deadline = DateTimeOffset.Now + ReconnectWindow;
                    log.Info($"'{app.Id}': connection dropped; will keep reconnecting until {deadline:HH:mm}");
                }
                if (deadline is { } until && DateTimeOffset.Now < until)
                {
                    session.SetState(SessionState.Reconnecting, $"Connection dropped; reconnecting until {until:HH:mm}", until);
                    await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                    continue;
                }
                throw new ScrcpyFailedException(code, session.Tail);
            }
            session.SetState(SessionState.Ended);
        }
        catch (OperationCanceledException) when (session.StopRequested)
        {
            session.SetState(SessionState.Ended);
        }
        catch (Exception e)
        {
            log.Info($"ERROR '{app.Id}': {e.Message}");
            session.SetState(SessionState.Failed, e.Message);
        }

        if (session.State == SessionState.Ended)
        {
            lock (_lock) _sessions.Remove(session);
            SessionRemoved?.Invoke(session);
        }
        if (serial is not null)
        {
            try { await SleepPhoneIfIdleAsync(serial).ConfigureAwait(false); }
            catch (Exception e) { log.Info($"Could not check whether to put the phone back to sleep: {e.Message}"); }
        }
    }

    private async Task<int> RunScrcpyAsync(ScrcpySession session, IReadOnlyList<string> args)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(session.LogFile)!);
        var gate = new Lock();
        var closed = false;
        using var logFile = new StreamWriter(
            new FileStream(session.LogFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
            new UTF8Encoding(false)) { AutoFlush = true };
        logFile.WriteLine($"{Environment.NewLine}===== {DateTimeOffset.Now.ToString("s", CultureInfo.InvariantCulture)} =====");

        using var process = Process.Start(ProcessRunner.CreateStartInfo(tools.Scrcpy, args, tools.ScrcpyEnvironment))
            ?? throw new InvalidOperationException("Could not start scrcpy");
        session.Started(process);
        if (session.StopRequested) _ = CloseAsync(process);   // Stop arrived while scrcpy was starting

        void OnLine(string line)
        {
            lock (gate)
            {
                if (!closed) logFile.WriteLine(line);
            }
            session.AddOutput(line);
            if (FpsLine().Match(line) is { Success: true } m)
                session.SetFps(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
        }

        async Task Pump(StreamReader reader)
        {
            try
            {
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line) OnLine(line);
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        var pumps = Task.WhenAll(Task.Run(() => Pump(process.StandardOutput)), Task.Run(() => Pump(process.StandardError)));
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            // scrcpy's adb children (or an adb server it started) can keep the pipes open.
            await Task.WhenAny(pumps, Task.Delay(2000)).ConfigureAwait(false);
            return process.ExitCode;
        }
        finally
        {
            lock (gate) closed = true;
            session.Exited();
        }
    }

    private static async Task CloseAsync(Process process)
    {
        try
        {
            if (process.HasExited) return;
            if (process.CloseMainWindow())
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                    return;
                }
                catch (OperationCanceledException) { }
            }
            ProcessRunner.TryKill(process);
        }
        catch (InvalidOperationException) { }
    }

    /// <summary>
    /// scrcpy turns the phone screen back on as it exits. After the last window closes, if nobody unlocked the
    /// phone meanwhile, put it back to sleep. Windows opened by the Phase 0 scripts count as open sessions too.
    /// </summary>
    private async Task SleepPhoneIfIdleAsync(string serial)
    {
        if (HasActiveSessions || OtherScrcpyRunning()) return;
        await Task.Delay(1500).ConfigureAwait(false);   // let scrcpy's own cleanup finish first
        if (HasActiveSessions || OtherScrcpyRunning()) return;
        if (await adb.IsKeyguardShowingAsync(serial).ConfigureAwait(false))
        {
            await adb.SleepAsync(serial).ConfigureAwait(false);
            log.Info("Last session closed and phone is locked: put it back to sleep");
        }
    }

    private bool OtherScrcpyRunning()
    {
        var name = Path.GetFileNameWithoutExtension(tools.Scrcpy);
        var processes = Process.GetProcessesByName(name);
        foreach (var p in processes) p.Dispose();
        return processes.Length > 0;
    }

    private static string SafeFileName(string id)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(id.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    [GeneratedRegex(@"\b(\d+) fps\b")]
    private static partial Regex FpsLine();
}
