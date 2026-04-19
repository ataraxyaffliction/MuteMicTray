namespace MuteMicTray.Services;

public static class Logger
{
#if DEBUG
    private static readonly object Sync = new();
    private static readonly string LogPath;

    static Logger()
    {
        var appDataPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MuteMicTray");

        Directory.CreateDirectory(appDataPath);
        LogPath = Path.Combine(appDataPath, "log.txt");
    }
#endif

    public static void Info(string message)
    {
#if DEBUG
        Write("INFO", message);
#endif
    }

    public static void Error(string message)
    {
#if DEBUG
        Write("ERROR", message);
#endif
    }

    public static void Error(Exception ex, string message)
    {
#if DEBUG
        Write("ERROR", $"{message}{Environment.NewLine}{ex}");
#endif
    }

#if DEBUG
    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
        lock (Sync)
        {
            File.AppendAllText(LogPath, line);
        }
    }
#endif
}
