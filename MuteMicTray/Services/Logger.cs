using System.Diagnostics;

namespace MuteMicTray.Services;

internal static class Logger
{
    private const long MaximumLogSize = 1024 * 1024;
    private static readonly object Sync = new();
    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MuteMicTray");
    private static readonly string LogPath = Path.Combine(LogDirectory, "log.txt");
    private static readonly string PreviousLogPath = Path.Combine(LogDirectory, "log.previous.txt");

    [Conditional("DEBUG")]
    public static void Info(string message)
    {
        Write("INFO", message);
    }

    [Conditional("DEBUG")]
    public static void Error(string message)
    {
        Write("ERROR", message);
    }

    [Conditional("DEBUG")]
    public static void Error(Exception exception, string message)
    {
        Write("ERROR", $"{message}{Environment.NewLine}{exception}");
    }

    private static void Write(string level, string message)
    {
        try
        {
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
            lock (Sync)
            {
                Directory.CreateDirectory(LogDirectory);
                RotateIfNeeded();
                File.AppendAllText(LogPath, line);
            }
        }
        catch
        {
        }
    }

    private static void RotateIfNeeded()
    {
        FileInfo logFile = new(LogPath);
        if (!logFile.Exists || logFile.Length < MaximumLogSize)
        {
            return;
        }

        File.Move(LogPath, PreviousLogPath, true);
    }
}
