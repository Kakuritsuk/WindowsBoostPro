namespace WindowsBoostPro.Core.Infrastructure;

public enum LogLevel { Info, Warning, Error, Change }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Source, string Message)
{
    public override string ToString() => $"[{Time:yyyy-MM-dd HH:mm:ss}] [{Level}] [{Source}] {Message}";
}

/// <summary>Log detalhado em arquivo (um arquivo por dia) + evento para a interface.</summary>
public static class Logger
{
    private static readonly object Sync = new();
    public static event Action<LogEntry>? EntryWritten;

    public static string CurrentLogFile => Path.Combine(AppPaths.Logs, $"{DateTime.Now:yyyy-MM-dd}.log");

    public static void Info(string source, string message) => Write(LogLevel.Info, source, message);
    public static void Warn(string source, string message) => Write(LogLevel.Warning, source, message);
    public static void Change(string source, string message) => Write(LogLevel.Change, source, message);

    public static void Error(string source, string message, Exception? ex = null) =>
        Write(LogLevel.Error, source, ex is null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}");

    public static void Write(LogLevel level, string source, string message)
    {
        var entry = new LogEntry(DateTime.Now, level, source, message);
        lock (Sync)
        {
            try { File.AppendAllText(CurrentLogFile, entry + Environment.NewLine); }
            catch { /* log nunca deve derrubar o app */ }
        }
        try { EntryWritten?.Invoke(entry); } catch { }
    }

    public static IReadOnlyList<string> ReadRecent(int maxLines = 500)
    {
        try
        {
            var files = Directory.GetFiles(AppPaths.Logs, "*.log").OrderByDescending(f => f).Take(3).Reverse();
            var lines = new List<string>();
            foreach (var f in files)
            {
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs);
                while (sr.ReadLine() is { } l) lines.Add(l);
            }
            return lines.Skip(Math.Max(0, lines.Count - maxLines)).ToList();
        }
        catch { return Array.Empty<string>(); }
    }
}
