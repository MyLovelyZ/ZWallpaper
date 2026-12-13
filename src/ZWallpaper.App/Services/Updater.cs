using Velopack;
using Velopack.Sources;
using ZWallpaper.Core;

namespace ZWallpaper.App.Services;

/// <summary>
/// Updates from GitHub Releases (Velopack). An update is downloaded in the background and applied
/// when the user restarts from the tray or window, or otherwise the next time the app exits.
/// Only works in an installed copy, not in a dev build or the portable zip.
/// </summary>
public sealed class Updater
{
    public const string RepositoryUrl = "https://github.com/MyLovelyZ/ZWallpaper";

    private readonly UpdateManager _manager;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private VelopackAsset? _ready;

    public Updater()
    {
        // Pre-releases too: every release so far is an alpha.
        _manager = new UpdateManager(new GithubSource(RepositoryUrl, accessToken: null, prerelease: true));
        _ready = _manager.IsInstalled ? _manager.UpdatePendingRestart : null;
    }

    /// <summary>Installed with Setup.exe, so updates can be applied.</summary>
    public bool IsInstalled => _manager.IsInstalled;

    /// <summary>Version downloaded and waiting for a restart, or null.</summary>
    public string? ReadyVersion => _ready?.Version.ToString();

    /// <summary>An update finished downloading. Raised on a background thread.</summary>
    public event Action<string>? UpdateReady;

    /// <summary>Checks GitHub and downloads a newer version if there is one.</summary>
    /// <returns>The version that is ready to install, or null if this one is the newest.</returns>
    public async Task<string?> CheckAndDownloadAsync()
    {
        if (!IsInstalled)
            throw new InvalidOperationException("Updates work in the installed app (from ZWallpaper-win-Setup.exe), not in this copy.");

        await _busy.WaitAsync();
        try
        {
            var info = await _manager.CheckForUpdatesAsync();
            if (info is null)
                return ReadyVersion;

            var version = info.TargetFullRelease.Version.ToString();
            if (ReadyVersion == version)
                return version;

            Log.Info($"Update {version} found; downloading");
            await _manager.DownloadUpdatesAsync(info);
            _ready = info.TargetFullRelease;
            Log.Info($"Update {version} downloaded");
            UpdateReady?.Invoke(version);
            return version;
        }
        finally
        {
            _busy.Release();
        }
    }

    /// <summary>
    /// Starts Velopack's updater, which waits for this process to exit and then installs the
    /// downloaded version. The caller then shuts the app down normally (wallpapers stopped cleanly).
    /// </summary>
    /// <param name="restart">Start the new version afterwards (in the tray).</param>
    /// <returns>False if there is nothing to install.</returns>
    public bool InstallOnExit(bool restart)
    {
        if (_ready is null || !IsInstalled)
            return false;
        Log.Info($"Installing update {ReadyVersion} on exit (restart: {restart})");
        _manager.WaitExitThenApplyUpdates(_ready, silent: true, restart: restart, restartArgs: ["--minimized"]);
        return true;
    }
}
