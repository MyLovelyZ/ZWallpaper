using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using ZWallpaper.App.Services;
using ZWallpaper.Core;

namespace ZWallpaper.App.ViewModels;

public enum PlaylistKind { Wallpapers, Music }

/// <summary>How a list changed: <see cref="Added"/> when files were picked or dropped, not just removed or moved.</summary>
public sealed record PlaylistChange(bool Added);

/// <summary>One file or folder in a list.</summary>
public sealed class PlaylistEntry(string path)
{
    public string Path { get; } = path;
    public bool IsFolder { get; } = Directory.Exists(path);

    public string Name => IsFolder
        ? System.IO.Path.GetFileName(Path.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : Path
        : System.IO.Path.GetFileName(Path);

    public string Icon => IsFolder ? "📁" : MediaFiles.IsImage(Path) ? "🖼" : MediaFiles.IsAudio(Path) ? "♪" : "▶";

    /// <summary>Second column: where the file is, or what a folder means.</summary>
    public string Where => IsFolder ? "folder: everything in it" : System.IO.Path.GetDirectoryName(Path) ?? "";
}

/// <summary>
/// An editable list of files and folders: a wallpaper's videos and pictures, or the songs of the music.
/// One file is a plain wallpaper; more (or a folder) make a playlist.
/// </summary>
public sealed class PlaylistEditor : ObservableObject
{
    private readonly PlaylistKind _kind;
    private readonly IFileDialogs _dialogs;
    private readonly Func<string> _forWhat;
    private PlaylistEntry? _selected;

    /// <param name="forWhat">Ends the dialog titles: "for display 1", "for the music"…</param>
    public PlaylistEditor(PlaylistKind kind, IFileDialogs dialogs, Func<string> forWhat)
    {
        _kind = kind;
        _dialogs = dialogs;
        _forWhat = forWhat;
        BrowseCommand = new RelayCommand(Browse);
        AddFilesCommand = new RelayCommand(AddFiles);
        AddFolderCommand = new RelayCommand(AddFolder);
        RemoveCommand = new ParameterCommand<PlaylistEntry>(Remove);
        MoveUpCommand = new ParameterCommand<PlaylistEntry>(e => Move(e, -1), e => Entries.IndexOf(e) > 0);
        MoveDownCommand = new ParameterCommand<PlaylistEntry>(e => Move(e, +1), e => Entries.IndexOf(e) is var i && i >= 0 && i < Entries.Count - 1);
    }

    /// <summary>The list changed (files added, removed or moved).</summary>
    public event EventHandler<PlaylistChange>? Changed;

    public ObservableCollection<PlaylistEntry> Entries { get; } = [];

    public PlaylistEntry? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }

    public IReadOnlyList<string> Paths => Entries.Select(e => e.Path).ToList();
    public bool IsEmpty => Entries.Count == 0;

    /// <summary>Several files: they can be put in order.</summary>
    public bool CanReorder => Entries.Count > 1;

    public string EmptyText => _kind == PlaylistKind.Wallpapers
        ? "Drop videos and pictures here, or click Choose…"
        : "Drop songs or a folder of them here, or click Choose…";

    public string BrowseTip => _kind == PlaylistKind.Wallpapers
        ? "Pick one or more videos and pictures to show instead."
        : "Pick one or more songs to play instead.";

    public string AddFilesTip => _kind == PlaylistKind.Wallpapers
        ? "Pick more videos and pictures. They take turns with the ones in the list."
        : "Pick more songs to add to the end of the list.";

    public string AddFolderTip => _kind == PlaylistKind.Wallpapers
        ? "Every video and picture in a folder (and its subfolders) takes turns. Files added to it later join in."
        : "Every song in a folder (and its subfolders). Songs added to it later join in.";

    public RelayCommand BrowseCommand { get; }
    public RelayCommand AddFilesCommand { get; }
    public RelayCommand AddFolderCommand { get; }

    /// <summary>The row's ✕, ↑ and ↓ buttons (the entry is the parameter).</summary>
    public ParameterCommand<PlaylistEntry> RemoveCommand { get; }
    public ParameterCommand<PlaylistEntry> MoveUpCommand { get; }
    public ParameterCommand<PlaylistEntry> MoveDownCommand { get; }

    /// <summary>Can this list hold that file? (Folders always.)</summary>
    public bool Accepts(string path) =>
        Directory.Exists(path) || (_kind == PlaylistKind.Wallpapers ? MediaFiles.IsSupported(path) : MediaFiles.IsAudio(path));

    /// <summary>Replaces the list. Returns the paths it can't hold (wrong kind of file).</summary>
    public IReadOnlyList<string> Set(IEnumerable<string> paths)
    {
        var all = paths.ToList();
        var rejected = all.Where(p => !Accepts(p)).ToList();
        var accepted = all.Except(rejected).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (accepted.Count == 0 && all.Count > 0)
            return rejected; // nothing usable: keep what was there
        if (accepted.SequenceEqual(Paths, StringComparer.OrdinalIgnoreCase))
            return rejected;
        Entries.Clear();
        foreach (var path in accepted)
            Entries.Add(new PlaylistEntry(path));
        Selected = null;
        RaiseChanged(added: true);
        return rejected;
    }

    /// <summary>Adds to the end of the list (skipping what's already in it). Returns the paths it can't hold.</summary>
    public IReadOnlyList<string> Add(IEnumerable<string> paths)
    {
        var rejected = new List<string>();
        bool added = false;
        foreach (var path in paths)
        {
            if (!Accepts(path))
                rejected.Add(path);
            else if (!Entries.Any(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                Entries.Add(new PlaylistEntry(path));
                added = true;
            }
        }
        if (added)
            RaiseChanged(added: true);
        return rejected;
    }

    private void Browse()
    {
        if (_dialogs.PickFiles(Title("Choose"), Filter, StartFolder) is { } files)
            Set(files);
    }

    private void AddFiles()
    {
        if (_dialogs.PickFiles(Title("Add"), Filter, StartFolder) is { } files)
            Add(files);
    }

    private void AddFolder()
    {
        var title = _kind == PlaylistKind.Wallpapers ? $"Add a folder of videos and pictures {_forWhat()}" : "Add a folder of songs";
        if (_dialogs.PickFolder(title, StartFolder) is { } folder)
            Add([folder]);
    }

    private void Remove(PlaylistEntry entry)
    {
        if (!Entries.Remove(entry))
            return;
        if (ReferenceEquals(_selected, entry))
            Selected = null;
        RaiseChanged(added: false);
    }

    private void Move(PlaylistEntry entry, int by)
    {
        int from = Entries.IndexOf(entry), to = from + by;
        if (from < 0 || to < 0 || to >= Entries.Count)
            return;
        Entries.Move(from, to);
        Selected = entry;
        RaiseChanged(added: false);
    }

    private void RaiseChanged(bool added)
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanReorder));
        CommandManager.InvalidateRequerySuggested();
        Changed?.Invoke(this, new PlaylistChange(added));
    }

    private string Title(string verb) => _kind == PlaylistKind.Wallpapers
        ? $"{verb} videos and pictures {_forWhat()}"
        : $"{verb} songs";

    /// <summary>Where the dialogs open: next to the last file in the list, if any.</summary>
    private string? StartFolder => Entries.LastOrDefault() is { } last
        ? (last.IsFolder ? last.Path : Path.GetDirectoryName(last.Path))
        : null;

    private string Filter
    {
        get
        {
            static string Patterns(IEnumerable<string> extensions) => string.Join(";", extensions.Select(e => "*" + e));
            return _kind == PlaylistKind.Wallpapers
                ? $"Videos and pictures|{Patterns(MediaFiles.VideoExtensions.Concat(MediaFiles.ImageExtensions))}" +
                  $"|Videos|{Patterns(MediaFiles.VideoExtensions)}|Pictures|{Patterns(MediaFiles.ImageExtensions)}|All files|*.*"
                : $"Music|{Patterns(MediaFiles.AudioExtensions)}|All files|*.*";
        }
    }
}
