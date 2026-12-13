using System.Diagnostics;

namespace ZWallpaper.Core;

/// <summary>Minimal thread-safe file log: %AppData%\ZWallpaper\logs\zwallpaper.log (rolls over to zwallpaper.old.log at 1 MB).</summary>
public static class Log
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();
    private static string? s_path;
    private static long s_size;

    public static string? FilePath => s_path;

    public static void Init(string dataDirectory)
    {
        var dir = Path.Combine(dataDirectory, "logs");
        Directory.CreateDirectory(dir);
        lock (Gate)
        {
            s_path = Path.Combine(dir, "zwallpaper.log");
            try { s_size = File.Exists(s_path) ? new FileInfo(s_path).Length : 0; }
            catch { s_size = 0; }
        }
        Info($"---- ZWallpaper {AppInfo.Version} started (pid {Environment.ProcessId}, Windows {Environment.OSVersion.Version}) ----");
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level,-5} {message}";
        Debug.WriteLine(line);
        if (s_path is null)
            return;
        lock (Gate)
        {
            try
            {
                // Keep at most ~2 MB on disk: the current file plus one older one.
                if (s_size > MaxBytes)
                {
                    File.Move(s_path, Path.ChangeExtension(s_path, ".old.log"), overwrite: true);
                    s_size = 0;
                }
                line += Environment.NewLine;
                File.AppendAllText(s_path, line);
                s_size += System.Text.Encoding.UTF8.GetByteCount(line);
            }
            catch { /* logging must never crash the app */ }
        }
    }
}
