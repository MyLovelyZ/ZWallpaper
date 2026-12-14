# ZWallpaper project structure

This document walks through every folder in the repository, one at a time: what the folder is for,
what each file in it does, and how it connects to the rest. For how to build and run the app, see
the [README](README.md). For what is planned, see [docs/ROADMAP.md](docs/ROADMAP.md) and [todo.md](todo.md).

## At a glance

```
ZWallpaper/
├── src/                          The app itself: five C# projects
│   ├── ZWallpaper.Core/          Settings, models, logging. No Windows or UI code
│   ├── ZWallpaper.Desktop/       Win32 plumbing: the desktop's wallpaper layer, monitors, power, GPUs
│   │   └── Native/               Hand-written Win32 P/Invoke declarations
│   ├── ZWallpaper.Mpv/           Thin C# binding over libmpv (the video player)
│   ├── ZWallpaper.Players/       Video and image wallpapers, and the engine that runs them
│   └── ZWallpaper.App/           The WPF window, tray icon, auto-update. Builds ZWallpaper.exe
│       ├── Assets/               App icon
│       ├── Properties/PublishProfiles/   Release build settings
│       ├── Services/             Single instance, Start with Windows, tray icon, updater
│       └── ViewModels/           MVVM view models behind the window
├── tests/
│   └── ZWallpaper.Tests/         xUnit tests: the engine against a fake desktop, image drawing
├── poc/
│   └── ZWallpaper.Poc/           Phase 0 console app, kept as a debugging tool
├── lib/
│   └── libmpv/                   Where libmpv-2.dll goes (downloaded, not committed)
├── docs/                         Roadmap
│   └── release-notes/            One Markdown file per released version
├── tools/                        PowerShell scripts: release build, icon generator
├── dist/                         Release output (generated, git-ignored)
│   ├── publish/
│   └── releases/
├── Directory.Build.props         Shared build settings for every project
├── ZWallpaper.slnx               The solution file
├── dotnet-tools.json             Pins the Velopack CLI (vpk)
├── README.md, todo.md, LICENSE, THIRD-PARTY-NOTICES.md
└── .gitignore
```

## How the projects depend on each other

```
ZWallpaper.App ─────► ZWallpaper.Players ─────► ZWallpaper.Mpv
   │    │                 │    │
   │    │                 │    └──────────────► ZWallpaper.Desktop
   │    │                 └───────────────────► ZWallpaper.Core
   │    └─────────────────────────────────────► ZWallpaper.Desktop
   └──────────────────────────────────────────► ZWallpaper.Core

ZWallpaper.Tests ─► ZWallpaper.Players   (and through it, everything below)
ZWallpaper.Poc   ─► ZWallpaper.Desktop, ZWallpaper.Mpv
```

The three bottom projects (`Core`, `Desktop`, `Mpv`) don't reference any other project in the
solution. Keep it that way: it is what lets the engine be tested with a fake desktop, and the PoC
run without the WPF app.

Every project targets `net10.0-windows`, with nullable reference types and implicit usings on
(set once in [Directory.Build.props](Directory.Build.props)).

---

## Root files

| File | What it is |
|---|---|
| [ZWallpaper.slnx](ZWallpaper.slnx) | The solution, in the new XML `.slnx` format. Groups the projects into `/src/`, `/tests/` and `/poc/` folders. Open it in Visual Studio or Rider, or let `dotnet build` / `dotnet test` find it. |
| [Directory.Build.props](Directory.Build.props) | MSBuild settings shared by every project: target framework `net10.0-windows`, `Nullable`, `ImplicitUsings`, latest C# version, and silencing `SYSLIB1054` (the suggestion to use `LibraryImport` instead of `DllImport`). |
| [dotnet-tools.json](dotnet-tools.json) | Local .NET tool manifest. Pins `vpk` (the Velopack packaging CLI) to 1.2.161, the same version as the `Velopack` NuGet package the app uses. `tools/publish.ps1` runs `dotnet tool restore` to get it. |
| [README.md](README.md) | User-facing intro (download, features, how to use) plus a developer section (build, test, release, how the desktop trick works). |
| [todo.md](todo.md) | Short-term checklist: what's left before a public release, and the next features in order. |
| [LICENSE](LICENSE) | GNU GPL v3. Copied into the app's output as `LICENSE.txt`. |
| [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) | Licences of what ships inside the app (libmpv/FFmpeg, .NET, Velopack). Copied into the app's output. |
| [.gitignore](.gitignore) | Ignores `bin/`, `obj/`, `.vs/`, `.vscode/`, user files, `lib/libmpv/*.dll` and `*.7z` (≈100 MB), and `dist/`. |

---

## `src/`

The shipping app. Five class-library or executable projects, layered from "knows nothing about
Windows" (`Core`) up to "the window the user clicks on" (`App`). Only `ZWallpaper.App` produces an
executable (`ZWallpaper.exe`); the other four are libraries it loads.

---

### `src/ZWallpaper.Core/`

**Purpose:** plain data and persistence. Models, settings file, log file, version number.
It has no Win32 calls, no UI code and no project references, so anything can use it.

| File | Contents |
|---|---|
| [AppInfo.cs](src/ZWallpaper.Core/AppInfo.cs) | `AppInfo.Version`: the app version read from the entry assembly (from `<Version>` in `ZWallpaper.App.csproj`), with the `+<git commit>` suffix removed. Shown in the window and written to the log. `AppInfo.IsDevBuild` (Debug builds) and `AppInfo.Name` ("ZWallpaper (dev)"): a dev build uses its own data folder, single-instance lock and Start with Windows entry, so it never touches an installed copy. |
| [Log.cs](src/ZWallpaper.Core/Log.cs) | `Log`: a tiny thread-safe file logger. Writes to `%AppData%\ZWallpaper\logs\zwallpaper.log` and rolls over to `zwallpaper.old.log` at 1 MB, so at most ~2 MB on disk. `Log.Info` / `Log.Error`. Never throws. |
| [Models.cs](src/ZWallpaper.Core/Models.cs) | The data types the whole app shares: <br>• `FitMode`: Fill, Fit, Stretch, Center, Tile (Tile is images only). <br>• `WallpaperLayout`: PerDisplay, Duplicate (same on all), Span (one across all). <br>• `WallpaperSettings`: an immutable record (path, fit, audio, volume, speed, `Loop`, and an optional `Playlist`) describing what to show. Value equality makes "did anything change?" a simple `==`. <br>• `Playlist`: the files and folders that take turns, how long each stays (`ChangeSeconds`, or `WhenVideoEnds`), and shuffle. <br>• `MusicSettings`: the songs and folders for the background music, shuffle and volume. <br>• `MediaFiles`: which extensions count as video (played by mpv, GIF included), image (decoded by Windows) or audio, and `Expand()`, which turns folders into their files (subfolders too, hidden and system files skipped, in natural order, at most 5000). `NaturalComparer` sorts "2" before "10". <br>• `MonitorSettings`: the saved, mutable form of one wallpaper, plus `Active` (was it running when the app closed), the playlist (`Items`, `ChangeSeconds`, `Shuffle`) and where it was (`NowShowing`, `ShownSince`). The file is stored as `videoPath` in JSON for compatibility with older versions. <br>• `MusicChoice`: the saved music (songs, shuffle, volume, `Active`, `NowPlaying`). <br>• `AppSettings`: the whole settings file: per-monitor settings keyed by monitor ID, the layout, the shared "all displays" wallpaper, the music, last folder, every pause option, the update-check option, and the apps to sleep for (`SleepApps`). <br>• `SleepApp`: one app ZWallpaper sleeps for while it's open: its program file name (`blender.exe`, matched wherever it's installed), its name ("Blender") and where it was found (for its icon). |
| [SettingsStore.cs](src/ZWallpaper.Core/SettingsStore.cs) | `SettingsStore`: loads and saves `AppSettings` as indented camelCase JSON in `%AppData%\ZWallpaper\settings.json`. Saves go through a `.tmp` file so a crash can't leave a half-written file. A corrupt file is copied to `settings.json.corrupt` and the app starts with defaults. Tests can point it at another folder. |
| [ZWallpaper.Core.csproj](src/ZWallpaper.Core/ZWallpaper.Core.csproj) | Plain class library, no references. |

---

### `src/ZWallpaper.Desktop/`

**Purpose:** everything that talks to the Windows desktop directly. Finding the hidden layer between
the wallpaper and the icons, creating the window a wallpaper is drawn into, listing monitors,
spotting fullscreen apps, following power state, and matching monitors to GPUs.
No WPF, no mpv. `AllowUnsafeBlocks` is on because `GpuAdapters` and `PowerWatcher` use function
pointers.

| File | Contents |
|---|---|
| [DesktopHost.cs](src/ZWallpaper.Desktop/DesktopHost.cs) | The core of the "WorkerW trick". `DesktopHost.Locate()` finds Explorer's `Progman` window, sends it the undocumented `0x052C` message so Explorer creates a `WorkerW` layer, and works out which of the two desktop layouts Windows is using (`DesktopLayout.Legacy` for Windows 10 / 11 before 24H2, `DesktopLayout.Raised` for 24H2 and later). `Attach()` re-parents a wallpaper window into that layer, right under the icons and above the static wallpaper. `Place()` moves it to a screen rectangle (handling monitors at negative coordinates). `RefreshWallpaper()` re-applies the Windows wallpaper so the desktop repaints after we leave. `IsAlive` goes false when Explorer restarts. `AttachMode` lets the PoC force a parent for debugging. |
| [WallpaperWindow.cs](src/ZWallpaper.Desktop/WallpaperWindow.cs) | `WallpaperWindow`: the borderless, black, click-through (`HTTRANSPARENT`), never-activating window a wallpaper lives in. mpv draws into it as a child window for videos; for images it paints a `GdiBitmap` itself on `WM_PAINT` (and on `WM_PRINTCLIENT`, for screenshot tools), and the same way a video's last frame while its player is unloaded (`SetPicture`, `ClearPicture`). Raises `Destroyed` when it goes away, including when Explorer takes it down. Also holds `MessageLoop`, a plain Win32 message pump. |
| [DesktopThread.cs](src/ZWallpaper.Desktop/DesktopThread.cs) | `DesktopThread`: a dedicated STA thread with its own Win32 message loop that owns every wallpaper window. `InvokeAsync()` runs work on it. Wallpaper windows are children of Explorer's windows, and Windows links the input queues of such parent/child threads; keeping them off the WPF UI thread means a busy UI can't freeze the desktop and the other way round. |
| [MonitorManager.cs](src/ZWallpaper.Desktop/MonitorManager.cs) | `MonitorManager.GetMonitors()`: every monitor, primary first then left to right, as `MonitorInfo` (bounds, work area, DPI, refresh rate, and a stable `Id` from the device interface path, used as the settings key). `GetVirtualScreen()`: the box around all monitors. |
| [MonitorDetails.cs](src/ZWallpaper.Desktop/MonitorDetails.cs) | `MonitorManager.GetDetails()`: each monitor's friendly name and fastest refresh rate (`MonitorDetails`). The name comes from the DisplayConfig API (the EDID name, with the maker's three-letter code spelled out: "LEN L27q-30" becomes "Lenovo L27q-30"; a laptop's own screen is "Built-in display"). The refresh rate is the fastest display mode at the current resolution. It takes ~25 ms (it walks every mode), so only the window calls it, never the engine. |
| [ScreenRect.cs](src/ZWallpaper.Desktop/ScreenRect.cs) | `ScreenRect`: a rectangle in physical screen pixels (the process is per-monitor DPI aware). |
| [FullscreenDetector.cs](src/ZWallpaper.Desktop/FullscreenDetector.cs) | `FullscreenDetector.Find()`: one `EnumWindows` pass that returns app windows covering a monitor (fullscreen) or maximized on it. Skips the desktop, taskbars, Start/Alt+Tab, overlays (tool, transparent, no-activate windows), faded-out layered windows and cloaked windows. `FullscreenWindow` carries the result plus a friendly app name for the status line ("Google Chrome is fullscreen on this display"). |
| [PowerWatcher.cs](src/ZWallpaper.Desktop/PowerWatcher.cs) | `PowerWatcher`: follows screen on/off, AC vs battery, and Battery Saver / Energy Saver through `PowerSettingRegisterNotification` callbacks (no window needed). Raises `Changed` on a system thread. Settings that don't exist on older Windows are skipped. |
| [AppWatcher.cs](src/ZWallpaper.Desktop/AppWatcher.cs) | `AppWatcher`: tells when one of the apps to sleep for is running, by program file name. While none is, a Toolhelp process snapshot every 2 s (`RunningProcesses.Find`, well under a millisecond); while one is, it waits on the process handles themselves and costs nothing until one exits, then looks again. `Watch()` changes the list. Raises `Changed(program or null)` on its own thread. |
| [OpenApps.cs](src/ZWallpaper.Desktop/OpenApps.cs) | `OpenApps.List()`: the apps with a main window open now, one per program, by name, for the "Add an open app" menu. Leaves out ZWallpaper and the parts of Windows that are always running (`IsAlwaysRunning`: Explorer and the like; sleeping for them would mean never waking up). `AppProgram` names a program from its version information (description, else product name, else file name). |
| [EfficiencyMode.cs](src/ZWallpaper.Desktop/EfficiencyMode.cs) | `EfficiencyMode.Set(on)`: Task Manager's Efficiency mode for this process: EcoQoS (`SetProcessInformation` with execution-speed throttling: slow, frugal cores at low clock) plus idle priority. Off hands the decision back to Windows and restores normal priority. |
| [GpuAdapters.cs](src/ZWallpaper.Desktop/GpuAdapters.cs) | `GpuAdapters.AdapterFor(@"\\.\DISPLAY1")`: walks DXGI adapters and outputs (raw COM vtable calls) to find which GPU drives a monitor, so the video can be decoded and rendered there. On two-GPU laptops this avoids copying frames between GPUs and lets the other GPU sleep. Returns null on any failure (system default GPU is used). |
| [GdiBitmap.cs](src/ZWallpaper.Desktop/GdiBitmap.cs) | `GdiBitmap`: a 32-bit top-down DIB section with direct access to its BGRA pixels. A still wallpaper is one screen-sized `GdiBitmap`; `WallpaperWindow` blits it. |
| [DesktopDiagnostics.cs](src/ZWallpaper.Desktop/DesktopDiagnostics.cs) | `DumpTree()`: prints the `Progman` / `WorkerW` window tree with our window marked `<== ZWallpaper`. The first thing to check when a wallpaper doesn't show (`ZWallpaper.Poc --diag`). |
| [ProcessHardening.cs](src/ZWallpaper.Desktop/ProcessHardening.cs) | `ProcessHardening.Apply()`: `SetDllDirectory("")` at startup, so no DLL is ever loaded from the current directory (DLL planting). |
| [ProcessMemory.cs](src/ZWallpaper.Desktop/ProcessMemory.cs) | `ProcessMemory.Trim()`: a compacting GC followed by a working-set trim. Called when the app goes quiet (startup finished, settings window closed, asleep for an app). |
| [AssemblyInfo.cs](src/ZWallpaper.Desktop/AssemblyInfo.cs) | Restricts this assembly's `DllImport`s to System32 (they are all Windows system DLLs). |
| [ZWallpaper.Desktop.csproj](src/ZWallpaper.Desktop/ZWallpaper.Desktop.csproj) | Class library, no project references, unsafe code allowed. |

#### `src/ZWallpaper.Desktop/Native/`

| File | Contents |
|---|---|
| [NativeMethods.cs](src/ZWallpaper.Desktop/Native/NativeMethods.cs) | Every Win32 constant, struct and `DllImport` the desktop layer uses (user32, gdi32, dwmapi, shcore, kernel32), written by hand and grouped by topic: messages, window styles, `SetWindowPos`, monitors, wallpaper, DWM, GDI. `internal`, so nothing outside this project depends on it. Add new Win32 declarations here rather than scattering them. (A few one-off imports live next to their only user, e.g. `PowerWatcher` and `ProcessMemory`.) |

---

### `src/ZWallpaper.Mpv/`

**Purpose:** a thin, safe C# wrapper over libmpv's C client API (`libmpv-2.dll`). It knows nothing
about wallpapers beyond sensible default options; it just plays a file into a window handle.

| File | Contents |
|---|---|
| [LibMpv.cs](src/ZWallpaper.Mpv/LibMpv.cs) | Raw `DllImport`s for `mpv/client.h` (create, initialize, set option/property, command, wait for events, destroy), UTF-8 marshalling, the event IDs and struct offsets that are read, and `MpvException`. `internal`. |
| [MpvPlayer.cs](src/ZWallpaper.Mpv/MpvPlayer.cs) | `MpvPlayer`: one mpv instance embedded in a host window (`wid`), or with no window at all for sound only (the music). `WallpaperDefaults` holds the options every wallpaper starts with: `profile=fast`, `gpu-next` on D3D11, `hwdec=auto-safe`, infinite loop, `keep-open` (a video that doesn't loop holds its last frame instead of going black), no OSD/input/screensaver blocking, and no loading of user config, scripts, "watch later" positions or nearby subtitle/audio files. `Load()` (optionally starting at a position, used after unloading), `Command()`, `SetProperty()`, `GetProperty()`. A background `mpv-events` thread turns mpv events into `PlaybackStarted` / `PlaybackFailed` / `FileStarted` (path and playlist place) / `EndReached` (from the observed `eof-reached` property) / `FileEnded` and log lines. `MpvVideoInfo` describes what is playing (resolution, codec, fps, GPU or CPU decoding). |
| [AssemblyInfo.cs](src/ZWallpaper.Mpv/AssemblyInfo.cs) | Loads `libmpv-2.dll` only from the app's own folder (then safe system folders), never from PATH or the current directory. |
| [ZWallpaper.Mpv.csproj](src/ZWallpaper.Mpv/ZWallpaper.Mpv.csproj) | Class library, no references. The DLL itself is copied in by the App and PoC projects. |

---

### `src/ZWallpaper.Players/`

**Purpose:** the wallpaper logic. A wallpaper is a `WallpaperWindow` plus something that fills it
(mpv for videos, a pre-drawn bitmap for images). The `WallpaperEngine` decides which wallpapers
should run where, starts and stops them to match, and applies the pause and unload rules.
It references `Core`, `Desktop` and `Mpv`, and turns on WPF only for its imaging (WIC) classes;
there is no XAML here. `InternalsVisibleTo("ZWallpaper.Tests")` lets the tests use the internal
interfaces.

| File | Contents |
|---|---|
| [WallpaperEngine.cs](src/ZWallpaper.Players/WallpaperEngine.cs) | `WallpaperEngine`: a desired-state reconciler. Callers say what they *want*: a wallpaper per monitor (`SetAsync`) or a layout with one shared wallpaper (`SetLayoutAsync`: Duplicate or Span). `ReconcileAsync()` then stops what is no longer wanted (or whose monitor was unplugged, or that switched between video and image) and starts or updates the rest. It re-runs on display changes and re-attaches after Explorer restarts. Every 750 ms it checks the pause rules: fullscreen or maximized app on that monitor, PC locked, screen off, on battery, Energy Saver, or "Pause all". A wallpaper hidden for 60 s (`UnloadWhenHiddenAfter`) has its player unloaded to free memory and reloaded at the same spot once visible. `UpdateLive` / `UpdateSharedLive` apply volume/fit/speed changes (and a playlist's timing and shuffle) in place. Reports through `StatusChanged(monitorId, WallpaperStatus, detail)`. `SpanId` (`"*span*"`) is the id of the one spanning wallpaper. <br>**Playlists:** one `PlaylistRun` per display, or one (`SharedId`, `"*all*"`) for the shared layouts, so "same on all" moves every display together. The 750 ms check moves a playlist on when its time is up, but only while it can be seen (not paused, covered, locked or with the screen off); "when each video ends" follows the player's `Ended`. Broken files are skipped. `NextInPlaylist`, `ResumePlaylist` (carry on after a restart), and `PlaylistMoved` to tell the UI. A new file of another kind (video ↔ picture) starts before the old player goes, so there is no flash. <br>**Music:** `SetMusicAsync` starts, changes or stops the one `IMusicPlayer` (the same songs keep playing and only volume and shuffle change); `NextSong`; reported through `MusicChanged(MusicState)`. The same check pauses it for "Pause all", lock, screen off and fullscreen apps on any display. "Stop all" stops it too. <br>**Sleeping:** while `SleepingFor` names an app (set by `App` from the `AppWatcher`), each check pauses and unloads every video at once (`unloadAfter: 0`), pauses the music with "Sleeping while Blender is open", and does nothing else: no window scan, and playlists wait. Wallpapers and music started meanwhile open paused. Back to null, the normal rules apply again: videos reload where they were (or wait while a fullscreen app still hides them). |
| [PlaylistRun.cs](src/ZWallpaper.Players/PlaylistRun.cs) | `PlaylistRun`: where one playlist is. Its files (folders read again each round), the order (shuffled once per round, without starting a round with the file just shown), the current file and since when, whether it's due (`IsDue`), and moving on (`MoveNext`). Pure logic with the time passed in, so the tests can drive it. `PlaylistPosition` is what the UI gets ("3 of 12", the file, since when). |
| [Thumbnails.cs](src/ZWallpaper.Players/Thumbnails.cs) | `Thumbnails.CreateAsync()`: a small picture (640 px at most) of a wallpaper file for the previews, plus its full size. Pictures are decoded small by Windows' codecs with the EXIF rotation applied; for a video, mpv plays one frame 10 % in (`vo=image`, from the keyframe before it, no GPU decoder) and writes it to a JPEG in a temporary folder, deleted after. Never throws: null when the file can't be read. |
| [MusicPlayer.cs](src/ZWallpaper.Players/MusicPlayer.cs) | `MusicPlayer`: the background music. One sound-only `MpvPlayer` (no window, no video decoding, even for songs with cover art) playing mpv's own playlist of the songs, looped. It starts with the chosen song (`append-play`) and the rest follow in order, so a song always plays to its end before the next. Shuffle and unshuffle work while playing; a single song just loops. Raises `TrackChanged`, and `Failed` once no song in the list can be played. |
| [IWallpaperHost.cs](src/ZWallpaper.Players/IWallpaperHost.cs) | The seam that makes the engine testable. `IWallpaperHost` is what the engine needs from Windows (monitors, covering windows, shell ready, start a wallpaper, refresh after stopping, reset after an Explorer restart). `IWallpaper` is one running wallpaper as the engine sees it (pause, suspend/resume, apply, move, events, including `Ended` for a video that doesn't loop). `IMusicPlayer` is the background music as the engine sees it. `DesktopWallpaperHost` is the real implementation: owns the `DesktopThread`, locates the `DesktopHost`, picks the GPU per monitor, starts a `VideoWallpaper` or `ImageWallpaper`, and starts the `MusicPlayer`. |
| [VideoWallpaper.cs](src/ZWallpaper.Players/VideoWallpaper.cs) | `VideoWallpaper`: a `WallpaperWindow` + `MpvPlayer` on one monitor (or across all). Translates `WallpaperSettings` into mpv properties (fit → `panscan`/`keepaspect`/`video-unscaled`, audio, volume, speed, loop), sending only what changed. Raises `Ended` when a video that doesn't loop (a playlist changing as each video ends) reaches its end. `Suspend()` unloads mpv and remembers the position, first putting the frame on screen into our window as a still picture (mpv `screenshot-to-file`, drawn with the same fit by `ImageRenderer`), so the desktop doesn't go black; `Resume()` loads it again there, and the still picture is freed 2 s after the video plays. Refuses anything that isn't a local file (no URLs). Disposal shuts mpv down while the desktop thread is still pumping messages, since mpv's window is a child of ours. |
| [ImageWallpaper.cs](src/ZWallpaper.Players/ImageWallpaper.cs) | `ImageWallpaper`: a still picture in a `WallpaperWindow`. The image is drawn first, then the window is attached, so there's no black flash. After that nothing runs, so it is never paused or unloaded (pause/suspend are no-ops). New file, new fit or new size: redrawn in the background, then swapped in. |
| [ImageRenderer.cs](src/ZWallpaper.Players/ImageRenderer.cs) | `ImageRenderer.RenderAsync()`: decodes an image with Windows' own codecs (WIC through WPF), applies the EXIF rotation, and draws it once with the chosen fit onto a screen-sized `GdiBitmap`, on a short-lived thread of its own. `ImageLayout` holds the pure fit math (`Place`: where the image goes; `DecodeScale`: how small the decoder may make it, so a 24-megapixel photo isn't decoded at full size). `RenderedImage` is the result plus a summary line ("3840×2160 · JPG"). |
| [ZWallpaper.Players.csproj](src/ZWallpaper.Players/ZWallpaper.Players.csproj) | References Core, Desktop, Mpv. `UseWPF` for imaging only. |

---

### `src/ZWallpaper.App/`

**Purpose:** the desktop application users run: startup, the settings window, the tray icon,
single-instance handling, Start with Windows, and auto-update. It builds `ZWallpaper.exe`
(`AssemblyName` is `ZWallpaper`). The version number of a release lives in this project's
`<Version>`.

Notable project settings in [ZWallpaper.App.csproj](src/ZWallpaper.App/ZWallpaper.App.csproj):
WPF with no Windows Forms (the tray icon is plain Win32, which keeps ~8 MB out of the download),
x64 only (libmpv is 64-bit), its own `Main` in `Program.cs` so Velopack runs first, non-concurrent GC
(lighter at rest), the `Velopack` NuGet package, and copying `libmpv-2.dll`, `LICENSE` and
`THIRD-PARTY-NOTICES.md` into the output.

| File | Contents |
|---|---|
| [Program.cs](src/ZWallpaper.App/Program.cs) | The real entry point. Runs Velopack's hooks first (install/uninstall/update arguments are handled and the process exits); removes the Start with Windows entry on uninstall; only auto-applies a pending update when no other copy is running. Then starts the WPF `App`. |
| [App.xaml](src/ZWallpaper.App/App.xaml) | Application resources: the converters and the shared styles (`Card`, `SectionTitle`, `SecondaryText`, `FieldLabel`). `ShutdownMode="OnExplicitShutdown"`, because closing the window must not quit the app. |
| [App.xaml.cs](src/ZWallpaper.App/App.xaml.cs) | Startup and shutdown wiring. In order: DLL hardening, single-instance check (a second launch just shows the first one's window), log, crash handlers, CPU rendering for the window (WPF's GPU path left windows blank on some machines), the Windows 11 Fluent theme, settings, `WallpaperEngine`, `Updater`, `MainViewModel`, `PowerWatcher`, the `AppWatcher` for the apps to sleep for, the tray icon and its menu, the update timer (30 s after start, then every 12 h), debounced display-change handling, lock/unlock handling, then restoring the wallpapers that were running. The window is created on open and thrown away on close, followed by a memory trim. Sleeping: when one of those apps opens, it sets `WallpaperEngine.SleepingFor`; 3 s later, once the videos are unloaded and if the window is closed, it trims memory and turns on Efficiency mode (off again while the window is open, so it answers quickly). When the app closes, Efficiency mode goes off before the videos load again. Also handles Exit and "Restart to update". |
| [MainWindow.xaml](src/ZWallpaper.App/MainWindow.xaml) | The settings window: a header with **Pause all** / **Stop all**, a dismissible message banner, and three tabs. **Wallpaper**: the three layout choices; the displays map (a scaled copy of the real monitor layout; each tile shows the display's number, name, resolution and refresh rate over a preview of its wallpaper, dimmed while it's off); and the panel for the selected display or for all displays: title, a status strip with **Next** (running playlists) and **Start** or **Stop**, the file list (`FileList` template: rows with ✕ and, under the mouse, ↑ ↓; **Choose…** / **Add more…** / **Add a folder…**), the playlist's Change + Shuffle, Fit, Sound + volume for videos, and Speed under **More options**. **Music**: status strip with **Next song** and **Play** or **Stop**, the songs list, Volume, Shuffle. **Settings**: Start with Windows, the four pause rules, **Sleep while these apps are open** (a sleeping status line, the list of apps with icon and ✕, **Add an open app** with its menu, **Browse for an app…**), updates (automatic checks, **Check now**, **Restart to update**, version), and **Open log folder**. There is no Apply button: picked files show right away. |
| [MainWindow.xaml.cs](src/ZWallpaper.App/MainWindow.xaml.cs) | Code-behind is drag & drop (dropped files go to `MainViewModel.DropFiles`: videos and pictures to the wallpaper being edited, songs to the music, a folder to whichever it holds more of) and opening the "Add an open app" menu under its button. Everything else is bindings. |
| [Converters.cs](src/ZWallpaper.App/Converters.cs) | `NullToCollapsedConverter`: hides an element when its value is null or empty (e.g. the message banner). |
| [app.manifest](src/ZWallpaper.App/app.manifest) | Required for the desktop trick to work: runs `asInvoker` (same integrity level as explorer.exe, never elevated), declares Windows 10/11 compatibility (without it, layered child windows aren't allowed, and the 24H2+ layout needs them), and Per-Monitor DPI v2 (so all coordinates are physical pixels). |

#### `src/ZWallpaper.App/Assets/`

| File | Contents |
|---|---|
| `zwallpaper.ico` | The app icon (violet-to-blue rounded square with a white "Z"), at 16 to 256 px. Embedded in the exe and used for the tray icon and the installer. Generated by [tools/make-icon.ps1](tools/make-icon.ps1); edit the script and re-run it rather than editing the `.ico` by hand. |

#### `src/ZWallpaper.App/Properties/PublishProfiles/`

| File | Contents |
|---|---|
| [win-x64.pubxml](src/ZWallpaper.App/Properties/PublishProfiles/win-x64.pubxml) | The release build: Release, `win-x64`, self-contained (the .NET runtime is included, users install nothing), ReadyToRun (faster start), no PDBs, not single-file, no trimming (WPF doesn't support it). Output goes to `dist/publish/`. Used by `tools/publish.ps1`, or by hand: `dotnet publish src/ZWallpaper.App -p:PublishProfile=win-x64`. |

#### `src/ZWallpaper.App/Services/`

App-level helpers that aren't part of the UI.

| File | Contents |
|---|---|
| [Previews.cs](src/ZWallpaper.App/Services/Previews.cs) | `Previews`: the thumbnails for the displays map, made once per file (again if it changes on disk); the last 12 are kept, and all are let go when the window closes. |
| [AppIcons.cs](src/ZWallpaper.App/Services/AppIcons.cs) | `AppIcons.Of(path)`: a program's icon as Explorer shows it (`SHGetFileInfo`), or the plain program icon if the file is gone; cached. |
| [FileDialogs.cs](src/ZWallpaper.App/Services/FileDialogs.cs) | `IFileDialogs`: the open-files (several at once) and pick-a-folder dialogs, starting in the last folder used and remembering the new one, and `PickProgram` (an .exe, or the program a shortcut opens, starting in Program Files). An interface so the view models don't open windows themselves. |
| [SingleInstance.cs](src/ZWallpaper.App/Services/SingleInstance.cs) | One ZWallpaper per user session (two would fight over the desktop). A named mutex holds the lock; a named event lets a second launch ask the running one to show its window. `IsRunning()` is also used by `Program.cs` to decide whether an update may install on startup. |
| [StartupRegistration.cs](src/ZWallpaper.App/Services/StartupRegistration.cs) | "Start with Windows" through `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, launching with `--minimized` (straight to the tray). Counts as on only if the entry points at *this* exe. |
| [TrayIcon.cs](src/ZWallpaper.App/Services/TrayIcon.cs) | The notification-area icon, written directly against `Shell_NotifyIcon` and a Win32 popup menu instead of Windows Forms. Left click opens the window; the right-click menu is rebuilt each time it opens (`TrayMenuItem`). Balloon notifications (with a click action), a one-time "still running in the tray" hint, re-adding the icon when Explorer restarts (`TaskbarCreated`), and light/dark menus that follow Windows. |
| [Updater.cs](src/ZWallpaper.App/Services/Updater.cs) | Auto-update through Velopack's `UpdateManager` reading GitHub Releases (pre-releases included). `CheckAndDownloadAsync()` downloads a newer version in the background and raises `UpdateReady`; `InstallOnExit()` hands over to Velopack's updater, which installs once the app has exited (optionally restarting it in the tray). Only works in an installed copy, not in a dev build or the portable zip. |

#### `src/ZWallpaper.App/ViewModels/`

The MVVM layer: the window binds to these, and they talk to the `WallpaperEngine` and the settings.
No MVVM library is used; the two base types are in `Mvvm.cs`.

| File | Contents |
|---|---|
| [Mvvm.cs](src/ZWallpaper.App/ViewModels/Mvvm.cs) | `ObservableObject` (`INotifyPropertyChanged` with `SetProperty`), `RelayCommand` (sync or async `ICommand`; disabled while an async run is in progress, so a double-click on **Start** can't start two wallpapers; exceptions go to a shared `ErrorHandler` that shows them in the window), and `ParameterCommand<T>` (acts on its parameter: a list row's own ✕ ↑ ↓ buttons). |
| [WallpaperViewModel.cs](src/ZWallpaper.App/ViewModels/WallpaperViewModel.cs) | `WallpaperViewModel`: the abstract base for "one wallpaper's settings and status" that the settings panel shows: the files (a `PlaylistEditor`; more than one, or a folder, makes a playlist), the playlist's change time and shuffle, fit (Tile only offered when there are pictures), sound, volume, speed (0.25× to 2×), the status in two lines (`StatusText`: "Playing · beach.mp4"; `StatusDetails`: "3 of 12 · 2560×1440 · H264 · GPU decoding"), `CanStart` for the Start button, and the tile text in the displays map. The status and tile describe what is running (the saved files), not a list that was just edited and is about to replace them. Raises `LiveSettingChanged` for changes that apply immediately, `SettingChanged` for anything that must be saved, and `FilesEdited` when someone changes the files (not when a layout switch copies them in). Also holds `AllDisplaysViewModel`, the shared wallpaper of the "same on all" and "one across all" layouts. |
| [MonitorViewModel.cs](src/ZWallpaper.App/ViewModels/MonitorViewModel.cs) | `MonitorViewModel`: one display. Its hardware info (number, friendly name, resolution, refresh rate and the fastest one it can do, scale), its own wallpaper settings (inherits `WallpaperViewModel`), and its tile in the displays map: position, size, and the `Preview` brush, the wallpaper's thumbnail placed with the same fit math the wallpaper uses (`ImageLayout.Place`), over this display or, spanned, over all of them, so the tiles show one picture across. In the shared layouts its tile shows the shared wallpaper instead. |
| [PlaylistEditor.cs](src/ZWallpaper.App/ViewModels/PlaylistEditor.cs) | `PlaylistEditor`: an editable list of files and folders (`PlaylistEntry`: icon, name, where it is), used for a wallpaper's files and for the music. Choose (`BrowseCommand`, replaces the list), Add more, Add a folder, and per-row Remove / move up / move down; refuses files of the wrong kind; raises `Changed` with a `PlaylistChange` that says whether files were added (picked or dropped) or only removed or moved. |
| [MusicViewModel.cs](src/ZWallpaper.App/ViewModels/MusicViewModel.cs) | `MusicViewModel`: the Music tab. The songs (a `PlaylistEditor`; picked songs start playing a moment later, and removing or moving some updates music that's on), shuffle and volume (applied live), Play / Stop / Next song, the status line ("Playing · song (2 of 9)"), saving, and starting the music again at the saved song after a restart. |
| [SleepAppsViewModel.cs](src/ZWallpaper.App/ViewModels/SleepAppsViewModel.cs) | `SleepAppsViewModel`: the Settings tab's apps to sleep for (`SleepAppEntry`: program file name, name, icon). Add one from the open apps (`RefreshOpenApps`, `AddCommand`) or by browsing for it, remove one, refuse apps that are always running, save, and raise `Changed` so `App` watches the new list. `SetSleeping` and `SleepingText` for the status line, `NameOf` for the engine's status text. |
| [MainViewModel.cs](src/ZWallpaper.App/ViewModels/MainViewModel.cs) | The window's view model. Owns the list of monitors and the selection, the layout switch, the `Current` wallpaper the panel edits, the `Music`, the `SleepApps`, all commands (Start, Stop, Next, Pause all, Stop all, Open log folder, Check for updates, Restart to update), dropped files, the option checkboxes, the selected tab, and the message banner. Edited files go on the desktop by themselves: `ShowSoon` waits 350 ms (so several quick removals restart the wallpaper once), then starts it if files were added or it was on, and takes it off when the list is empty; a running playlist carries on with the file on screen (`CarryOn`). Restores the running wallpapers (playlists at the file they were on) and the music at startup (waiting for Explorer if needed), remembers where playlists are as they move, keeps the map's previews up to date while the window is open (`PreviewsShown`, set by `App`), rebuilds the monitor list on display changes, forwards live changes to the engine, turns engine status events into UI state, and saves settings. |

---

## `tests/`

### `tests/ZWallpaper.Tests/`

**Purpose:** automated tests. Run with `dotnet test`; `tools/publish.ps1` runs them before every
release build and stops if any fail. xUnit 2.9, x64. References `ZWallpaper.Players` (and through it
Core, Desktop and Mpv) and uses its internals.

| File | Contents |
|---|---|
| [Fakes.cs](tests/ZWallpaper.Tests/Fakes.cs) | `FakeHost` implements `IWallpaperHost` with monitors, covering windows and shell state the test controls, and can be told to fail starts. `FakeWallpaper` implements `IWallpaper` and records what the engine asked of it (applied settings, pauses, suspends, resumes, disposal), and can say a video ended. `FakeMusic` stands in for the music player (song changes, failures, skips). No mpv, no real windows, no monitors needed. |
| [PlaylistAndMusicTests.cs](tests/ZWallpaper.Tests/PlaylistAndMusicTests.cs) | Playlists: timed changes and wrapping round, shuffle rounds, "when each video ends" (and a minute for pictures), waiting while paused or out of sight, skipping broken files, empty and missing folders, folders read in natural order, "same on all" moving every display together, resuming after a restart, live timing changes, Next. Music: folder order, starting at a saved song, live volume and shuffle, every pause rule (and the ones that don't apply to music), Stop all, failures and NextSong. Uses a test clock, so nothing waits for real. |
| [WallpaperEngineTests.cs](tests/ZWallpaper.Tests/WallpaperEngineTests.cs) | The engine's rules, each as a readable test name: starting/stopping per monitor, applying changes in place, monitors unplugged and plugged back, resolution changes, start failures and a missing libmpv, Explorer restarts, "Pause all", every automatic pause rule and how they combine, unloading after a minute hidden and reloading at the right state, the Span and Duplicate layouts, sound on the main display only, and images never being paused, unloaded or scanned for. Time is passed in (`CheckNow(now)`), so nothing waits for real. |
| [SleepTests.cs](tests/ZWallpaper.Tests/SleepTests.cs) | Sleeping for an app, against the fake desktop: every video unloaded at once and the music paused, no window scans and pictures left alone, waking up (playing again, still paused after "Pause all", or waiting under a fullscreen app), another app taking over, playlists waiting, and videos or music started while asleep opening paused. `AppWatcherTests` use real processes: finding the test's own process by name, and noticing a `ping.exe` it starts and stops (and one taken off the list). |
| [ImageRendererTests.cs](tests/ZWallpaper.Tests/ImageRendererTests.cs) | Image wallpapers: the fit math in `ImageLayout`, and real decoding plus drawing checked pixel by pixel (Fit bars, Fill cropping, Center, Tile, downscaling keeping colours, EXIF rotation, a clear error for a non-image). Test images are written by hand as BMP files in a temporary folder. |
| [ZWallpaper.Tests.csproj](tests/ZWallpaper.Tests/ZWallpaper.Tests.csproj) | xUnit test project; `Xunit` is a global using. |

---

## `poc/`

### `poc/ZWallpaper.Poc/`

**Purpose:** the Phase 0 proof of concept: a console app that plays a looping video behind the
desktop icons using only `ZWallpaper.Desktop` and `ZWallpaper.Mpv`. It isn't shipped. It stays
in the repo as a debugging tool for when a wallpaper doesn't show on some Windows version, because
it exposes switches the real app hides.

| File | Contents |
|---|---|
| [Program.cs](poc/ZWallpaper.Poc/Program.cs) | Lists monitors, optionally reports fullscreen apps, locates the desktop, creates a `WallpaperWindow`, attaches it, starts `MpvPlayer`, and runs the message loop. Keys while running: **P** pause, **M** mute, **I** info (decoder, CPU, RAM), **Q** quit. Restores the desktop on exit. |
| [PocOptions.cs](poc/ZWallpaper.Poc/PocOptions.cs) | Command-line parsing and help text. Modes: `--monitors`, `--diag`, `--fullscreen`. Options: `--monitor`, `--span`, `--fit`, `--audio`, `--volume`, `--log`, `--duration`, `--mpv name=value`. Debug switches for the 24H2+ desktop: `--attach auto\|progman\|workerw`, `--no-layered`, `--no-flip`. |
| [app.manifest](poc/ZWallpaper.Poc/app.manifest) | Same manifest requirements as the app (asInvoker, Windows 10/11 compatibility, Per-Monitor DPI v2). |
| [ZWallpaper.Poc.csproj](poc/ZWallpaper.Poc/ZWallpaper.Poc.csproj) | Console exe, x64, references Desktop and Mpv, copies `libmpv-2.dll` next to the exe. |

Example: `dotnet run --project poc/ZWallpaper.Poc -- "C:\path\to\video.mp4" --monitor 1 --fit fit --audio`

---

## `lib/`

### `lib/libmpv/`

**Purpose:** where the native video player DLL goes. It isn't in git (≈100 MB+); each developer
downloads it once.

| File | Contents |
|---|---|
| [README.md](lib/libmpv/README.md) | Where to download it (the shinchiro mpv Windows builds, the `mpv-dev-x86_64-*.7z` archive) and how to extract `libmpv-2.dll` here. |
| `libmpv-2.dll` | *(git-ignored)* The 64-bit libmpv, with FFmpeg and the other libraries statically linked in. Both `ZWallpaper.App.csproj` and `ZWallpaper.Poc.csproj` copy it into their output when it exists. Without it the app builds, but videos fail with a clear message; `tools/publish.ps1` refuses to build a release without it. Its source and licence are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md); update the build date there when you replace the DLL. |

---

## `docs/`

**Purpose:** longer-lived project documentation.

| File | Contents |
|---|---|
| [ROADMAP.md](docs/ROADMAP.md) | The overall plan: tech stack, solution layout, and Phases 0–8 (proof of concept, video app, images and music, multi-monitor, performance and power, library UI, reliability, packaging, extras) with what is done in each. Measurements (CPU/GPU/RAM) are recorded here. |

### `docs/release-notes/`

**Purpose:** one Markdown file per released version, named exactly after the version
(`<version>.md`, e.g. `0.1.0-alpha.2.md`). `tools/publish.ps1` passes it to Velopack as the release
notes, and with `-GitHub` it refuses to publish until the file exists. The text appears on the GitHub
release page, so it is written for end users: what's new, how to install, known issues.

| File | Contents |
|---|---|
| [0.1.0-alpha.1.md](docs/release-notes/0.1.0-alpha.1.md) | First test release: video wallpapers behind the icons. |
| [0.1.0-alpha.2.md](docs/release-notes/0.1.0-alpha.2.md) | Auto-update, pause on battery / Energy Saver, lower memory use. Tells alpha.1 users to install once by hand. |
| [0.2.0-alpha.1.md](docs/release-notes/0.2.0-alpha.1.md) | Pictures, layouts, playlists, background music, display previews. |
| [0.2.0-alpha.2.md](docs/release-notes/0.2.0-alpha.2.md) | Simpler window: Wallpaper / Music / Settings tabs, no Apply button, Start / Stop / Next under the title. |

---

## `tools/`

**Purpose:** developer scripts (PowerShell 7).

| File | Contents |
|---|---|
| [publish.ps1](tools/publish.ps1) | Builds a release. Steps: run the tests → `dotnet publish` with the `win-x64` profile into `dist/publish` → check the exe, libmpv, licence and notices are there → `vpk pack` (Velopack) into `dist/releases`. With `-GitHub` it first checks the tree is clean and pushed, the tag doesn't exist yet and the release notes are written; downloads the previous release so Velopack can build a small delta update; then uploads and publishes `v<version>` (versions with a suffix like `-alpha.2` become pre-releases). Parameters: `-Version` (defaults to the csproj's `<Version>`), `-GitHub`, `-SignParams` (code signing, once a certificate exists). |
| [make-icon.ps1](tools/make-icon.ps1) | Draws the app icon with System.Drawing and writes a multi-size `.ico` (16–64 px as BMP frames, 256 px as PNG) to `src/ZWallpaper.App/Assets/zwallpaper.ico`. `-Preview path.png` also saves a 256 px PNG to look at. |

---

## `dist/` (generated)

**Purpose:** output of `tools/publish.ps1`. Git-ignored, and both subfolders are deleted and rebuilt
on every run, so never keep anything here by hand. GitHub Releases is the record of past releases.

| Folder | Contents |
|---|---|
| `dist/publish/` | The self-contained app as it gets installed: `ZWallpaper.exe`, its DLLs, the whole .NET runtime and WPF, `libmpv-2.dll`, `LICENSE.txt`, `THIRD-PARTY-NOTICES.md`. A few hundred files, ~250 MB. |
| `dist/releases/` | What users download and what the updater reads: `ZWallpaper-win-Setup.exe` (the installer: per-user, no admin prompt, installs to `%LocalAppData%\ZWallpaper`), `ZWallpaper-win-Portable.zip` (unzip and run; doesn't self-update), `ZWallpaper-<version>-full.nupkg` and `-delta.nupkg` (update packages), and `releases.win.json` / `assets.win.json` / `RELEASES` (the update feed). |

## Other generated folders

Not documented further, all git-ignored: `bin/` and `obj/` inside each project (build output; a
debug build of the app ends up in `src/ZWallpaper.App/bin/Debug/net10.0-windows/ZWallpaper.exe`),
`.vs/` (Visual Studio), `.vscode/` (VS Code).

---

## Folders outside the repository that the app uses

| Path | What's there |
|---|---|
| `%AppData%\ZWallpaper\settings.json` | All settings (`AppSettings`), written by `SettingsStore`. A broken file is kept as `settings.json.corrupt`. |
| `%AppData%\ZWallpaper\logs\` | `zwallpaper.log` and `zwallpaper.old.log`. Users attach these to bug reports (**Open log folder** in the window). |
| `%AppData%\ZWallpaper.Dev\` | The same two things for Debug builds, kept apart from the installed app's. |
| `%LocalAppData%\ZWallpaper\` | The installed app, managed by Velopack (installer, updates, uninstall). |
| `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` → `ZWallpaper` | The Start with Windows entry. Removed on uninstall. A Debug build uses `ZWallpaper (dev)` instead. |

---

## Following one wallpaper through the folders

What happens when a user picks a video, to show how the folders fit together:

1. **`App/MainWindow.xaml`**: the **Choose…** button runs `PlaylistEditor.BrowseCommand`
   (**`App/ViewModels/PlaylistEditor.cs`**), which fills the list and raises `Changed`; the
   `WallpaperViewModel` passes it on as `FilesEdited`.
2. **`App/ViewModels/MainViewModel.cs`**: 350 ms later (`ShowSoon`), builds a `WallpaperSettings` (from **`Core/Models.cs`**)
   for the selected display, saves it through **`Core/SettingsStore.cs`**, and calls
   `WallpaperEngine.SetAsync(monitorId, settings)`.
3. **`Players/WallpaperEngine.cs`**: records what is wanted and reconciles: nothing is running on that
   monitor yet, so it asks the host to start one.
4. **`Players/IWallpaperHost.cs`** (`DesktopWallpaperHost`): locates the desktop with
   **`Desktop/DesktopHost.cs`** (on the **`Desktop/DesktopThread.cs`** thread), finds the monitor's GPU
   with **`Desktop/GpuAdapters.cs`**, and starts a `VideoWallpaper`.
5. **`Players/VideoWallpaper.cs`**: creates a **`Desktop/WallpaperWindow.cs`**, attaches it under the
   icons, and starts an **`Mpv/MpvPlayer.cs`** inside it, which loads `libmpv-2.dll` from
   **`lib/libmpv/`** (copied next to the exe at build time).
6. mpv's first frame raises `PlaybackStarted` → the engine raises `StatusChanged(Playing, …)` →
   `MainViewModel` updates the status line and the tile in the displays map.
7. From then on the engine's 750 ms check uses **`Desktop/FullscreenDetector.cs`** (and the lock and
   power state from **`App/App.xaml.cs`** and **`Desktop/PowerWatcher.cs`**) to pause, unload and reload it.

For a picture, step 5 uses **`Players/ImageWallpaper.cs`** and **`Players/ImageRenderer.cs`** instead
of mpv, and step 7 skips it entirely. For a playlist, step 3 first makes a **`Players/PlaylistRun.cs`**
(reading its folders) and starts its current file; step 7 then also moves it on when its time is up.

## Where new code goes

| You're adding… | Put it in |
|---|---|
| A new setting or saved field | `Core/Models.cs` (`AppSettings` or `MonitorSettings`), then expose it in `App/ViewModels/MainViewModel.cs` and `App/MainWindow.xaml` |
| A Win32 API call | `Desktop/Native/NativeMethods.cs`, used from a class in `Desktop/` |
| A new kind of wallpaper (web, shader…) | A new `IWallpaper` in `Players/`, started from `DesktopWallpaperHost` in `Players/IWallpaperHost.cs` |
| A new pause or unload rule | `Players/WallpaperEngine.cs`, with a test in `tests/ZWallpaper.Tests/WallpaperEngineTests.cs` (extend `Fakes.cs` if the fake desktop needs a new knob) |
| A new mpv option for every wallpaper | `MpvPlayer.WallpaperDefaults` in `Mpv/MpvPlayer.cs` |
| Something that isn't UI but belongs to the app (OS integration, updates) | `App/Services/` |
| Release notes for a new version | `docs/release-notes/<version>.md`, matching `<Version>` in `ZWallpaper.App.csproj` |
