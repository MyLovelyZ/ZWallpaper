using System.IO;
using Microsoft.Win32;
using ZWallpaper.Core;

namespace ZWallpaper.App.Services;

/// <summary>Picking files and folders. An interface so view models don't open real dialogs in tests.</summary>
public interface IFileDialogs
{
    /// <returns>The chosen files, or null if cancelled.</returns>
    IReadOnlyList<string>? PickFiles(string title, string filter, string? folder);

    /// <returns>The chosen folder, or null if cancelled.</returns>
    string? PickFolder(string title, string? folder);

    /// <returns>The chosen program (.exe, or what a shortcut points to), or null if cancelled.</returns>
    string? PickProgram(string title);
}

/// <summary>Windows' own file and folder dialogs, starting in the folder used last.</summary>
public sealed class FileDialogs(AppSettings settings) : IFileDialogs
{
    public IReadOnlyList<string>? PickFiles(string title, string filter, string? folder)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            Multiselect = true,
            InitialDirectory = Existing(folder) ?? Existing(settings.LastFolder),
        };
        if (dialog.ShowDialog() != true || dialog.FileNames.Length == 0)
            return null;
        settings.LastFolder = Path.GetDirectoryName(dialog.FileNames[0]);
        return dialog.FileNames;
    }

    public string? PickFolder(string title, string? folder)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            InitialDirectory = Existing(folder) ?? Existing(settings.LastFolder),
        };
        if (dialog.ShowDialog() != true)
            return null;
        settings.LastFolder = Path.GetDirectoryName(dialog.FolderName) ?? dialog.FolderName;
        return dialog.FolderName;
    }

    /// <summary>Starts in Program Files, and leaves the folder remembered for videos and songs alone.</summary>
    public string? PickProgram(string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "Programs and shortcuts (*.exe, *.lnk)|*.exe;*.lnk",
            DereferenceLinks = true, // a shortcut gives the program it opens
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private static string? Existing(string? folder) => folder is not null && Directory.Exists(folder) ? folder : null;
}
