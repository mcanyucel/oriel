// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;

namespace Oriel.Core;

public sealed record LogEntry(DateTimeOffset Time, string Message);

/// <summary>Connection and session steps, to a file (same line format as the scripts' launcher.log) and to the UI.</summary>
public sealed class OrielLog
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private readonly Lock _lock = new();

    public OrielLog(string logDirectory)
    {
        LogDirectory = logDirectory;
        FilePath = Path.Combine(logDirectory, "oriel.log");
    }

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Oriel", "logs");

    public string LogDirectory { get; }
    public string FilePath { get; }

    public event Action<LogEntry>? Written;

    public void Info(string message)
    {
        var entry = new LogEntry(DateTimeOffset.Now, message);
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                File.AppendAllText(FilePath, $"{entry.Time:yyyy-MM-dd HH:mm:ss} [{Environment.ProcessId}] {message}{Environment.NewLine}", Utf8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        Written?.Invoke(entry);
    }
}
