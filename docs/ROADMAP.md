# ZWallpaper roadmap

A Windows-only live wallpaper app: images, music, and hardware-decoded looping video behind the desktop icons.

## Tech stack

| Layer | Choice |
|---|---|
| Runtime | C# / .NET 10 (LTS), `net10.0-windows` |
| UI (Phase 5) | WPF + WPF-UI (Fluent), CommunityToolkit.Mvvm, H.NotifyIcon.Wpf |
| Win32 interop | Hand-written P/Invoke in `ZWallpaper.Desktop/Native` (CsWin32 is an option later) |
| Video / audio | libmpv (`libmpv-2.dll`), embedded with `--wid`, `hwdec=auto-safe` |
| Static images | WIC (WPF imaging) decode + compose once, painted with GDI into the same wallpaper window as video |
| Web / shader wallpapers | WebView2 (Phase 8) |
| Settings | System.Text.Json → `%AppData%\ZWallpaper\settings.json` |
| Logging | Serilog |
| Installer | Velopack |

## Solution layout

```
ZWallpaper.slnx
src/
  ZWallpaper.Desktop/   Win32: DesktopHost (WorkerW), MonitorManager, WallpaperWindow, diagnostics
  ZWallpaper.Mpv/       libmpv binding + MpvPlayer
  ZWallpaper.Core/      models, JSON settings, file log. No Win32 code
  ZWallpaper.Players/   VideoWallpaper (window + mpv), ImageWallpaper (window + GDI bitmap),
                        MusicPlayer (sound-only mpv), PlaylistRun,
                        WallpaperEngine (desired-state reconciler, layouts)
  ZWallpaper.App/       WPF UI (built-in Fluent theme) + tray icon
poc/
  ZWallpaper.Poc/       Phase 0 console app
lib/libmpv/             libmpv-2.dll (not committed)
```

## Phases

Recommended order: 0 → 1 → 3 → 4 → 2 → 5 → 6 → 7.

### Phase 0: Proof of concept ✅ working
- [x] Locate Progman, send 0x052C, find WorkerW: both the legacy and the 24H2+ "raised" layout
- [x] Borderless, click-through, non-activating surface window, re-parented into the wallpaper layer
- [x] libmpv renders into it: hardware decode, seamless loop, fill/fit/stretch
- [x] Monitor list: resolution, refresh rate, DPI scale, virtual-screen origin
- [x] Restore the desktop on exit
- [x] Tested on Windows 11 26H2 (raised layout), both monitors incl. the 150 %-scaled one at a
      negative origin: `hwdec=d3d11va`, `vo=gpu-next`, correct z-order, clean exit. Coexists
      with Lively (its windows stay below ours, WorkerW stays at the bottom).
- [ ] Visual check by eye, and CPU/RAM numbers (press **I** while running)

### Phase 1: Video wallpaper app ✅ done
- [x] `WallpaperEngine`: callers set the wanted video per monitor, the engine starts/updates/stops
      to match; re-run on display changes; re-attaches after explorer.exe restarts
- [x] Wallpaper windows live on their own `DesktopThread`, away from the UI thread
- [x] WPF window: display map mirroring the real layout, Browse / drag & drop, Fit, sound + volume
      (applied live), Apply / Stop, Pause all / Stop all, live status
      (resolution, codec, fps, GPU vs CPU decoding)
- [x] Settings in `%AppData%\ZWallpaper\settings.json`, keyed by stable monitor IDs; running
      wallpapers restored at startup
- [x] Tray icon (close = window freed, app stays in tray), single instance, Start with Windows (`--minimized`)
- [x] UI renders on the CPU: on this PC, WPF's GPU path leaves windows blank (any WPF app)
- [ ] Not yet verified by hand: explorer.exe restart recovery, monitor hot-plug, sign-in autostart

### Phase 2: Images and music
- [x] Static images (fill / fit / stretch / center / tile), drawn into our own wallpaper window rather than
      `IDesktopWallpaper`, so they work in every layout and switch to and from video without touching
      the Windows wallpaper. Decoded once at screen size (EXIF rotation applied), then only a GDI bitmap
      is kept (4 bytes a pixel: ~15 MB for a 1440p display); never paused or unloaded, and no window scanning while only
      pictures are on screen
- [x] Music: one sound-only mpv instance (no window, no video decoding) playing mpv's own playlist of the
      songs and folders, looped, with volume and shuffle applied live. Pauses with Pause all, on lock, with the
      screen off and while an app is fullscreen anywhere; not for maximized windows, battery or Energy Saver
- [x] Wallpaper playlists: files and folders (re-read each round, natural sort), every 10 s … 24 h or as each
      video ends (mpv `keep-open` + `eof-reached`), shuffle without repeats inside a round, Next, broken files
      skipped. A playlist only moves on while you can see it; its place is saved and resumed after a restart
- Replace `SPI_SETDESKWALLPAPER` refresh with `IDesktopWallpaper` (safe with slideshow and Spotlight)

### Phase 3: Multi-monitor and resolution changes
- [x] Layouts: one window per monitor (different or the same wallpaper on each), or one window spanning
      the bounding box of all monitors (rendered on the main display's GPU; paused only when every
      display is covered)
- React to `WM_DISPLAYCHANGE`, `WM_DPICHANGED`, monitor hot-plug: re-enumerate and re-place windows
- Per-monitor wallpaper assignment

### Phase 4: Performance and power
- [x] Pause when a fullscreen or maximized app covers that monitor (each can be switched off)
- [x] Pause while the PC is locked
- [x] Render each wallpaper on the GPU that drives its monitor (no cross-GPU copies, the other GPU can sleep)
- [x] mpv `profile=fast`: on Intel UHD, a 4K60 video went from 84 % GPU + dropped frames to 43 % and none
- [x] Pause while the display is off (`PowerSettingRegisterNotification`, GUID_CONSOLE_DISPLAY_STATE)
- [x] Unload the player after 60 s out of sight (fullscreen app, lock, screen off), reload at the same spot
  (keyframe seek) when visible: a paused 4K60 player still holds ~590 MB, unloaded ~105 MB. Reload ~0.6 s.
  Not for maximized windows, which come and go too often for a black blink each time.
- [x] Settings window built on open and thrown away on close, then the working set is trimmed
- [x] Pause on battery and while Energy Saver is on (options, on by default; still frame, never unloaded)
- [ ] Optional "High quality" toggle (mpv's default scalers) for strong GPUs
- Measured (1080p60 H.264 on the 2560×1600 screen, Intel UHD): 0.6 % CPU, 25 % GPU 3D, ~280 MB, flat
  over 3 minutes, 0 dropped frames

### Phase 5: Library and UI
- Library grid with thumbnails (mpv `screenshot-to-file`)
- [x] Playlists and slideshow timer (done in Phase 2)
- [x] Friendly monitor names (DisplayConfig API: the EDID name with its maker spelled out, "Built-in display" for
      a laptop's own screen) and the fastest refresh rate at the current resolution
- [x] Previews in the displays map: a picture shrunk, or one frame of a video grabbed by mpv (`vo=image`), placed
      with the wallpaper's own fit math, across the tiles when spanned; only while the window is open

### Phase 6: Reliability
- Explorer restart: hidden top-level window listens for `RegisterWindowMessage("TaskbarCreated")`, then `DesktopHost.Locate` again and re-attach
- Sleep/resume, GPU driver reset, crash recovery
- Log every handle `DesktopHost` finds
- Optional: player in a separate process for crash isolation

### Phase 7: Packaging and release (blockers for a public release)
- [x] `tools/publish.ps1`: Release build with the .NET runtime included, ReadyToRun, Velopack
  installer (`Setup.exe`, per-user, no admin) + portable zip; uninstall removes Start with Windows
- [x] Version shown in the window and written to the log
- Remaining release work is tracked in [todo.md](../todo.md).
- [x] Licence: GPL-3.0-or-later for ZWallpaper, which also covers the bundled GPL libmpv
- [x] Auto-update (Velopack `UpdateManager` + GitHub Releases), "Restart to update" in tray and window
- [x] Tray icon without Windows Forms (Shell_NotifyIcon + Win32 menu): installer 130 → 116 MB
- [x] "Open log folder" button; engine tests against a fake desktop (`tests/ZWallpaper.Tests`)
- [x] Publisher "MyLovelyZ"; install / uninstall / update tested on the dev PC
- Code signing (SmartScreen warns on unsigned downloads): apply at SignPath Foundation
- Keep libmpv/FFmpeg updated: video decoders are the main attack surface for malicious files
- Known, harmless: each wallpaper start/stop leaves 2 handles behind inside the GPU driver
  (measured: 0 with mpv's GPU output off); playing and switching videos doesn't

### Phase 8: Extras
- WebView2 web/shader wallpapers, mouse-interactive wallpapers (low-level mouse hook forwarding)
- Audio-reactive visuals (WASAPI loopback), hotkeys
- [x] Per-app rules: "Sleep while these apps are open". Toolhelp process list every 2 s, then a wait on the
      process handles; videos unloaded at once (last frame kept as a GDI picture), music paused, no window
      scans, Efficiency mode (EcoQoS + idle priority) once settled and while the window is closed
