using System.Diagnostics;

namespace ZWallpaper.Core;

/// <summary>Minimal thread-safe file log: %AppData%\ZWallpaper\logs\zwallpaper.log (rotated at 1 MB).</summary>
public static class Log
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();
    private static string? s_path;

    public static string? FilePath => s_path;

    public static void Init(string dataDirectory)
    {
        var dir = Path.Combine(dataDirectory, "logs");
        Directory.CreateDirectory(dir);
        s_path = Path.Combine(dir, "zwallpaper.log");
        try
        {
            if (File.Exists(s_path) && new FileInfo(s_path).Length > MaxBytes)
                File.Move(s_path, Path.Combine(dir, "zwallpaper.old.log"), overwrite: true);
        }
        catch { /* best effort */ }
        Info($"---- ZWallpaper started (pid {Environment.ProcessId}) ----");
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
            try { File.AppendAllText(s_path, line + Environment.NewLine); }
            catch { /* logging must never crash the app */ }
        }
    }
}
