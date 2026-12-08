// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Oriel.Core.Adb;

/// <summary>Exit code plus stdout and stderr together, trimmed.</summary>
public sealed record CommandResult(int ExitCode, string Output);

public static class ProcessRunner
{
    /// <summary>Runs a tool to completion with a hard timeout (throws <see cref="TimeoutException"/>).</summary>
    public static async Task<CommandResult> RunAsync(
        string fileName,
        IReadOnlyList<string> args,
        TimeSpan timeout,
        CancellationToken ct = default,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        using var process = Process.Start(CreateStartInfo(fileName, args, environment))
            ?? throw new InvalidOperationException($"Could not start {fileName}");
        var stdout = new StreamCollector(process.StandardOutput);
        var stderr = new StreamCollector(process.StandardError);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException(
                $"{Path.GetFileNameWithoutExtension(fileName)} {string.Join(' ', args)} timed out after {timeout.TotalSeconds:0} s");
        }

        // When adb starts its server, the server can inherit our pipes and hold them open for its whole
        // life, so never wait for end-of-stream for long.
        await Task.WhenAny(Task.WhenAll(stdout.Completion, stderr.Completion), Task.Delay(2000, CancellationToken.None))
            .ConfigureAwait(false);
        return new CommandResult(process.ExitCode, (stdout.Text + "\n" + stderr.Text).Trim());
    }

    public static ProcessStartInfo CreateStartInfo(
        string fileName, IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? environment = null)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            // scrcpy prints UTF-8 (app names like "ekşicep").
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (environment is not null)
            foreach (var (k, v) in environment) psi.Environment[k] = v;
        return psi;
    }

    /// <summary>
    /// Kills only the process itself, never its tree: adb and scrcpy may have started the adb server as a
    /// child, and killing that would also drop Android Studio's devices.
    /// </summary>
    public static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: false);
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    private sealed class StreamCollector
    {
        private readonly StringBuilder _text = new();
        private readonly Lock _lock = new();

        public StreamCollector(StreamReader reader) => Completion = Task.Run(() => PumpAsync(reader));

        public Task Completion { get; }

        public string Text
        {
            get { lock (_lock) return _text.ToString(); }
        }

        private async Task PumpAsync(StreamReader reader)
        {
            var buffer = new char[4096];
            try
            {
                int n;
                while ((n = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
                    lock (_lock) _text.Append(buffer, 0, n);
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }
    }
}
