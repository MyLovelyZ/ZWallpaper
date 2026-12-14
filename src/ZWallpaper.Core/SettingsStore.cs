using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZWallpaper.Core;

/// <summary>Loads and saves <see cref="AppSettings"/> as JSON in %AppData%\ZWallpaper.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // Keep paths and monitor IDs readable (no \u0026 for '&'). The file is local, never served as HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                     AppInfo.IsDevBuild ? "ZWallpaper.Dev" : "ZWallpaper");

    /// <param name="directory">Where settings.json lives; normally <see cref="DataDirectory"/> (tests use another).</param>
    public SettingsStore(string? directory = null) => FilePath = Path.Combine(directory ?? DataDirectory, "settings.json");

    public string FilePath { get; }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new AppSettings();
                // A hand-edited file can hold nulls where the app expects values.
                settings.Monitors ??= new();
                settings.AllDisplays ??= new();
                settings.Music ??= new();
                settings.Music.Items ??= [];
                settings.SleepApps ??= [];
                settings.SleepApps.RemoveAll(a => a is null || string.IsNullOrWhiteSpace(a.Program));
                foreach (var key in settings.Monitors.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList())
                    settings.Monitors.Remove(key);
                return settings;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Error($"Could not read {FilePath}; starting with defaults", ex);
            TryBackupCorruptFile();
        }
        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            // Write to a temp file first so a crash mid-write can't leave a half-written settings file.
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Could not save {FilePath}", ex);
        }
    }

    private void TryBackupCorruptFile()
    {
        try { File.Copy(FilePath, FilePath + ".corrupt", overwrite: true); }
        catch { /* best effort */ }
    }
}
