# ZWallpaper

Live video and picture wallpapers for Windows: a looping video or a picture behind your desktop icons, on every display.
Free and open source under the [GNU GPL v3](LICENSE) (or later).

> **Alpha:** it works, but hasn't been tested on many PCs yet. Problems? Open an issue and attach
> `%AppData%\ZWallpaper\logs\zwallpaper.log`.

## Download
1. Go to [**Releases**](../../releases) and download **ZWallpaper-win-Setup.exe**.
2. Run it. If Windows says "Windows protected your PC" (the app isn't code-signed yet), click
   **More info**, then **Run anyway**.

Windows 11 or 10, 64-bit. Uninstall from Windows Settings > Apps.

## Features
- Videos (decoded on the GPU) and pictures (JPG, PNG, BMP, WebP, TIFF, HEIC/AVIF with the Windows extensions)
- Three layouts: a different wallpaper on each display, the same one on all of them, or one video or
  picture stretched across all displays as if they were one big screen
- Fill / Fit / Stretch / Center (and Tile for pictures); for videos also sound, volume, and speed 0.25× to 2×
- Playlists: several videos and pictures (or whole folders) taking turns every 10 seconds to every 24 hours,
  or as each video ends; in order or shuffled, and they carry on where they were after a restart
- Background music: your own songs or folders of them (MP3, M4A, FLAC, WAV, OGG, Opus…), one after another
  and round again, in order or shuffled. A song always plays to its end before the next. Pauses with the
  wallpapers, on lock, with the screen off and while something is fullscreen (not for maximized windows)
- Pauses by itself while a game or app is fullscreen or maximized on that display, while the PC is locked,
  while the screen is off, and (optional, on by default) on battery or with Energy Saver on. Hidden for over a minute (game, lock, screen off), the video is unloaded
  to free its memory and picks up where it left off when you can see it again
- Sleeps while the apps you choose are open (Blender, a game, a video editor…): the videos give back their
  memory and graphics memory and leave a still picture on the desktop, the music pauses, and ZWallpaper
  drops to Windows' Efficiency mode until you close the app
- A map of your displays with their names ("Lenovo L27q-30"), resolution and refresh rate (and the fastest
  one they can do), each showing a preview of its wallpaper the way it sits on the screen
- Renders on the graphics card that drives each display (saves battery on laptops with two GPUs)
- System tray, Start with Windows, remembers your wallpapers
- Updates itself from GitHub Releases (can be switched off)

Coming next: a wallpaper library. See [todo.md](todo.md) and [docs/ROADMAP.md](docs/ROADMAP.md).

## How to use
The window has three tabs: **Wallpaper**, **Music** and **Settings**. Everything you change takes effect
right away; there is no Apply button.

1. On **Wallpaper**, with more than one display, pick a layout above the map: **Different on each display**,
   **Same on all**, or **One across all**. For a different wallpaper on each, click a display in the map
   (it mirrors your real monitor layout).
2. **Choose…** a video or picture, or drop one anywhere on the window: it goes on the desktop at once.
   For a playlist, pick several, or use **Add more…** / **Add a folder…** (a folder's new files join in
   later). Each row has ✕ to take it out, and ↑ ↓ (on the row under the mouse) to change the order.
   Then choose **Change** (every 10 seconds … every 24 hours, or when each video ends) and **Shuffle**;
   **Next** skips ahead.
3. Pick **Fit**. Across all displays, **Fill** crops the picture to cover them and **Stretch** squeezes it to fit.
   For videos, optionally **Play sound** and volume; speed is under **More options**. With the same video
   on every display, only the main display plays sound.
4. **Stop** takes the wallpaper off the desktop and keeps the list; **Start** puts it back.
5. On **Music**, choose songs or a folder (or drop them on the window): they start playing.
   **Next song** skips ahead; volume and shuffle apply live. Use it with a picture or a muted video.
6. **Settings** has Start with Windows, when to pause to save power, updates, and the log folder.
   Under **Sleep while these apps are open**, add the apps that need all of your PC's power: **Add an open
   app** lists the ones open now, **Browse for an app…** takes a program file or a shortcut to one.

Closing the window keeps wallpapers running in the tray; right-click the tray icon to pause, stop or exit.
Settings live in `%AppData%\ZWallpaper\settings.json`, logs in `%AppData%\ZWallpaper\logs\`
(**Open log folder** on the Settings tab; attach `zwallpaper.log` to bug reports).
New versions download in the background; the tray menu then offers **Restart to update**, or the
update installs the next time ZWallpaper starts.
Running wallpapers come back when the app starts again (and at sign-in with **Start with Windows**).

## For developers

### Run from source
```
dotnet run --project src/ZWallpaper.App
```
or start `src/ZWallpaper.App/bin/Debug/net10.0-windows/ZWallpaper.exe`.

A Debug build runs as **ZWallpaper (dev)**, separate from an installed copy: its own settings and logs
in `%AppData%\ZWallpaper.Dev`, its own tray icon and its own Start with Windows entry. So you can try
the latest code without touching your installed version or its settings. Both can run at once, but
their wallpapers would sit on top of each other: exit the installed one from its tray menu while
testing, then start it again from the Start menu (it brings its wallpapers back).

### Tests
```
dotnet test
```
Engine tests (start/stop, monitors coming and going, Explorer restarts, pause rules, unloading,
playlists, music) run against a fake desktop: no mpv or monitors needed. `tools/publish.ps1` runs them before every build.

### Prerequisites (to build)
- .NET 10 SDK: `winget install Microsoft.DotNet.SDK.10`
- `libmpv-2.dll` in `lib/libmpv/`: see [lib/libmpv/README.md](lib/libmpv/README.md)

### Build a release (exe + installer)
```
.\tools\publish.ps1                  # version from src/ZWallpaper.App/ZWallpaper.App.csproj
.\tools\publish.ps1 -Version 0.2.0   # or pick one
```
Output in `dist\releases\`:
- `ZWallpaper-win-Setup.exe`: the installer to give people. No admin prompt; installs to
  `%LocalAppData%\ZWallpaper`, adds Start menu and desktop shortcuts, uninstalls from
  Windows Settings > Apps.
- `ZWallpaper-win-Portable.zip`: unzip anywhere and run `ZWallpaper.exe`.
- `*.nupkg`, `releases.win.json`: the update feed (uploaded with each GitHub release).

The build includes the .NET runtime, so users don't need to install anything.
The installer is made with [Velopack](https://velopack.io); its `vpk` tool comes in with
`dotnet tool restore` (the script does that). Builds aren't code-signed yet, so Windows
SmartScreen shows a warning when the installer is downloaded. The installer is ~116 MB: libmpv
(49 MB compressed) and the .NET runtime (~65 MB). What's left before a public
release is in [todo.md](todo.md).

### Publish a release on GitHub
1. Set the new version in `src/ZWallpaper.App/ZWallpaper.App.csproj` (`<Version>`), e.g.
   `0.1.0-alpha.2`. A suffix like `-alpha.2` or `-beta.1` makes it a pre-release; `1.0.0` is a normal release.
2. Write what changed in `docs/release-notes/<version>.md` (shown on the release page).
3. Commit and push.
4. `.\tools\publish.ps1 -GitHub` builds it, creates the `v<version>` release on GitHub and
   uploads the installer. Needs the GitHub CLI, logged in (`gh auth login`).

### Proof-of-concept console app (Phase 0)
```
dotnet run --project poc/ZWallpaper.Poc -- --monitors
dotnet run --project poc/ZWallpaper.Poc -- --diag
dotnet run --project poc/ZWallpaper.Poc -- "C:\path\to\video.mp4" --monitor 1 --fit fit --audio
```
Keys while running: **P** pause, **M** mute, **I** info (decoder, CPU, RAM), **Q** quit.

### If the video doesn't show
1. Run the PoC with `--diag` and check where the `<== ZWallpaper` window ended up in the tree.
   It should sit **below** `SHELLDLL_DefView` (the icons) and **above** the wallpaper `WorkerW`.
2. On Windows 11 24H2+ try, one at a time: `--no-flip`, `--no-layered`, `--attach workerw`.
3. Run with `--log v` to see what mpv is doing.

### How it works
1. `DesktopHost.Locate` finds `Progman` and sends it the undocumented `0x052C` message, which makes
   Explorer create a `WorkerW` layer between the wallpaper and the icons.
   - **Before 24H2:** the icons move into a top-level `WorkerW`, and the empty `WorkerW` behind it is our parent.
   - **24H2 and later:** `SHELLDLL_DefView` and `WorkerW` are both *children* of `Progman`. Our window
     becomes a layered child of `Progman`, placed between them in z-order.
2. `WallpaperWindow` is a borderless, black, click-through (`HTTRANSPARENT`), non-activating window.
3. `MpvPlayer` embeds libmpv into that window (`wid`), with hardware decoding and an infinite loop.
4. On exit, mpv is shut down while the message loop keeps running (its window is a child of ours),
   then the static wallpaper is re-applied so the desktop repaints.
