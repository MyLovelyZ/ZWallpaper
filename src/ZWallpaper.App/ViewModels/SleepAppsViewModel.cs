using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media.Imaging;
using ZWallpaper.App.Services;
using ZWallpaper.Core;
using ZWallpaper.Desktop;

namespace ZWallpaper.App.ViewModels;

/// <summary>An app in the list, or one offered by "Add an open app".</summary>
public sealed class SleepAppEntry(string program, string name, string? path)
{
    /// <summary>The program file name, like "blender.exe".</summary>
    public string Program { get; } = program;
    public string Name { get; } = name;
    public string? Path { get; } = path;

    /// <summary>Loaded when first shown.</summary>
    public BitmapSource? Icon => IsPlaceholder ? null : AppIcons.Of(Path);

    /// <summary>"No other apps are open": a line in the menu that does nothing.</summary>
    public bool IsPlaceholder { get; init; }
}

/// <summary>
/// The Settings tab's apps that should have the whole PC, like Blender or a game. While one of them is open,
/// ZWallpaper sleeps (see <see cref="Players.WallpaperEngine.SleepingFor"/>); the app watcher in App.xaml.cs
/// looks for them.
/// </summary>
public sealed class SleepAppsViewModel : ObservableObject
{
    private readonly List<SleepApp> _saved;
    private readonly IFileDialogs _dialogs;
    private readonly Action _save;
    private string? _sleepingFor;

    /// <param name="save">Saves the settings now.</param>
    public SleepAppsViewModel(List<SleepApp> saved, IFileDialogs dialogs, Action save)
    {
        _saved = saved;
        _dialogs = dialogs;
        _save = save;
        foreach (var app in saved)
            Apps.Add(new SleepAppEntry(app.Program, string.IsNullOrWhiteSpace(app.Name) ? NameFromFile(app.Program) : app.Name, app.Path));

        AddCommand = new ParameterCommand<SleepAppEntry>(e => Add(e.Program, e.Name, e.Path), e => !e.IsPlaceholder);
        RemoveCommand = new ParameterCommand<SleepAppEntry>(Remove);
        BrowseCommand = new RelayCommand(Browse);
    }

    public ObservableCollection<SleepAppEntry> Apps { get; } = [];

    /// <summary>The apps with a window open, for the "Add an open app" menu (see <see cref="RefreshOpenApps"/>).</summary>
    public ObservableCollection<SleepAppEntry> OpenApps { get; } = [];

    public bool IsEmpty => Apps.Count == 0;

    /// <summary>The program file names to look for.</summary>
    public IReadOnlyList<string> Programs => Apps.Select(a => a.Program).ToList();

    /// <summary>The list changed.</summary>
    public event Action? Changed;

    public ParameterCommand<SleepAppEntry> AddCommand { get; }
    public ParameterCommand<SleepAppEntry> RemoveCommand { get; }
    public RelayCommand BrowseCommand { get; }

    /// <summary>Shown while sleeping, else null.</summary>
    public string? SleepingText => _sleepingFor is { } app
        ? $"Sleeping now, while {app} is open. Everything comes back when you close it."
        : null;

    /// <summary>The name of the app ZWallpaper is sleeping for, or null (on the UI thread).</summary>
    public void SetSleeping(string? name)
    {
        if (SetProperty(ref _sleepingFor, name, nameof(SleepingFor)))
            OnPropertyChanged(nameof(SleepingText));
    }

    public string? SleepingFor => _sleepingFor;

    /// <summary>The name to show for a program file name the watcher found.</summary>
    public string NameOf(string program) =>
        Apps.FirstOrDefault(a => SameProgram(a.Program, program))?.Name ?? NameFromFile(program);

    /// <summary>Fills <see cref="OpenApps"/> with the apps open now that aren't in the list yet.</summary>
    public void RefreshOpenApps()
    {
        OpenApps.Clear();
        try
        {
            foreach (var app in Desktop.OpenApps.List().Where(a => !Contains(a.FileName)))
                OpenApps.Add(new SleepAppEntry(app.FileName, app.Name, app.Path));
        }
        catch (Exception ex)
        {
            Log.Error("Couldn't list the open apps", ex);
        }
        if (OpenApps.Count == 0)
            OpenApps.Add(new SleepAppEntry("", "No other apps are open", null) { IsPlaceholder = true });
    }

    private void Browse()
    {
        if (_dialogs.PickProgram("Choose an app for ZWallpaper to sleep for") is not { } path)
            return;
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "That isn't a program. Choose the app's .exe file in its folder (usually in Program Files), or a shortcut to it.");
        var app = AppProgram.FromFile(path);
        Add(app.FileName, app.Name, app.Path);
    }

    private void Add(string program, string name, string? path)
    {
        if (Desktop.OpenApps.IsAlwaysRunning(program))
            throw new InvalidOperationException($"{name} is always running, so ZWallpaper would never wake up.");
        if (Contains(program))
            return;
        Apps.Add(new SleepAppEntry(program, name, path));
        _saved.Add(new SleepApp { Program = program, Name = name, Path = path });
        OnListChanged();
    }

    private void Remove(SleepAppEntry entry)
    {
        Apps.Remove(entry);
        _saved.RemoveAll(a => SameProgram(a.Program, entry.Program));
        OnListChanged();
    }

    private void OnListChanged()
    {
        OnPropertyChanged(nameof(IsEmpty));
        _save();
        Changed?.Invoke();
    }

    private bool Contains(string program) => Apps.Any(a => SameProgram(a.Program, program));

    private static bool SameProgram(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string NameFromFile(string program) => Path.GetFileNameWithoutExtension(program);
}
