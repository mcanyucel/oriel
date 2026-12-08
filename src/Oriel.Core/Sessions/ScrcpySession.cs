// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using Oriel.Core.Config;

namespace Oriel.Core.Sessions;

public enum SessionState
{
    Connecting,
    Running,
    /// <summary>The connection dropped mid-session; waiting for the phone to come back, then reopening the window.</summary>
    Reconnecting,
    Ended,
    Failed,
}

/// <summary>One app window: a scrcpy process, restarted after connection drops. Events fire on background threads.</summary>
public sealed class ScrcpySession
{
    private const int TailLines = 12;
    private readonly Queue<string> _tail = new();
    private readonly Lock _lock = new();

    internal ScrcpySession(AppProfile profile, string logFile)
    {
        Profile = profile;
        LogFile = logFile;
    }

    public AppProfile Profile { get; }
    public string LogFile { get; }
    public SessionState State { get; private set; } = SessionState.Connecting;
    public string? Message { get; private set; }
    public DateTimeOffset? RunningSince { get; private set; }
    public DateTimeOffset? ReconnectUntil { get; private set; }

    /// <summary>From scrcpy's <c>--print-fps</c> output, when the profile asks for it.</summary>
    public int? Fps { get; private set; }

    public int? ProcessId { get; private set; }
    public bool IsActive => State is SessionState.Connecting or SessionState.Running or SessionState.Reconnecting;

    public event Action<ScrcpySession>? Changed;

    internal CancellationTokenSource Cancellation { get; } = new();
    internal Process? Process { get; private set; }
    internal bool StopRequested { get; set; }
    internal Task? Run { get; set; }

    /// <summary>The last lines scrcpy printed, for error messages.</summary>
    public string Tail
    {
        get { lock (_lock) return string.Join('\n', _tail); }
    }

    internal void SetState(SessionState state, string? message = null, DateTimeOffset? reconnectUntil = null)
    {
        State = state;
        Message = message;
        ReconnectUntil = reconnectUntil;
        if (state != SessionState.Running) Fps = null;
        Changed?.Invoke(this);
    }

    internal void Started(Process process)
    {
        Process = process;
        ProcessId = process.Id;
        RunningSince = DateTimeOffset.Now;
        lock (_lock) _tail.Clear();
        SetState(SessionState.Running);
    }

    internal void Exited()
    {
        Process = null;
        ProcessId = null;
        RunningSince = null;
    }

    internal void AddOutput(string line)
    {
        lock (_lock)
        {
            _tail.Enqueue(line);
            while (_tail.Count > TailLines) _tail.Dequeue();
        }
    }

    internal void SetFps(int fps)
    {
        Fps = fps;
        Changed?.Invoke(this);
    }
}
