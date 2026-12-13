# ZWallpaper

Live wallpapers for Windows: images, music, and looping videos behind your desktop icons.
See [docs/ROADMAP.md](docs/ROADMAP.md) for the plan.

## Status: Phase 1 (desktop app)

### Run the app
```
dotnet run --project src/ZWallpaper.App
```
or start `src/ZWallpaper.App/bin/Debug/net10.0-windows/ZWallpaper.exe`.

1. Click a display in the **Displays** map (it mirrors your real monitor layout).
2. **Browse…** for a video, or drop a video file anywhere on the window.
3. Pick **Fit** (Fill / Fit / Stretch) and optionally **Play sound** + volume. These apply live.
4. Click **Apply**. **Use on all displays** copies the video to every monitor (sound stays on this one only).

Closing the window keeps wallpapers running in the tray; right-click the tray icon to pause, stop or exit.
Settings live in `%AppData%\ZWallpaper\settings.json`, logs in `%AppData%\ZWallpaper\logs\`.
Running wallpapers come back when the app starts again (and at sign-in with **Start with Windows**).

### Prerequisites (to build)
- .NET 10 SDK: `winget install Microsoft.DotNet.SDK.10`
- `libmpv-2.dll` in `lib/libmpv/`: see [lib/libmpv/README.md](lib/libmpv/README.md)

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
