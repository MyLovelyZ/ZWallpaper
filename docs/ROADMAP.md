# ZWallpaper roadmap

A Windows-only live wallpaper app: images, music, and hardware-decoded looping video behind the desktop icons.

## Tech stack

| Layer | Choice |
|---|---|
| Runtime | C# / .NET 10 (LTS), `net10.0-windows` |
| UI (Phase 5) | WPF + WPF-UI (Fluent), CommunityToolkit.Mvvm, H.NotifyIcon.Wpf |
| Win32 interop | Hand-written P/Invoke in `ZWallpaper.Desktop/Native` (CsWin32 is an option later) |
| Video / audio | libmpv (`libmpv-2.dll`), embedded with `--wid`, `hwdec=auto-safe` |
| Static images | `IDesktopWallpaper` COM API, per monitor |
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
  ZWallpaper.Players/   VideoWallpaper (window + mpv) and WallpaperEngine (desired-state reconciler)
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
      (applied live), Apply / Stop / Use on all displays, Pause all / Stop all, live status
      (resolution, codec, fps, GPU vs CPU decoding)
- [x] Settings in `%AppData%\ZWallpaper\settings.json`, keyed by stable monitor IDs; running
      wallpapers restored at startup
- [x] Tray icon (close = hide to tray), single instance, Start with Windows (`--minimized`)
- [x] UI renders on the CPU: on this PC, WPF's GPU path leaves windows blank (any WPF app)
- [ ] Not yet verified by hand: explorer.exe restart recovery, monitor hot-plug, sign-in autostart

### Phase 2: Images and music
- Static images via `IDesktopWallpaper` (fill / fit / stretch / center / tile), per monitor
- Audio-only mpv instance: playlist, volume, shuffle; alongside an image or a muted video
- Replace `SPI_SETDESKWALLPAPER` refresh with `IDesktopWallpaper` (safe with slideshow and Spotlight)

### Phase 3: Multi-monitor and resolution changes
- One surface window per monitor, or one spanning all of them
- React to `WM_DISPLAYCHANGE`, `WM_DPICHANGED`, monitor hot-plug: re-enumerate and re-place windows
- Per-monitor wallpaper assignment

### Phase 4: Performance and power
- Pause when a fullscreen or maximized window covers that monitor (`SHQueryUserNotificationState` + foreground window bounds)
- Pause on battery / power saver (`RegisterPowerSettingNotification`), lock screen, sleep
- Choose the GPU on hybrid laptops (iGPU for battery, dGPU for heavy 4K content)
- Target: < 2 % CPU, < 150 MB RAM for 1080p H.264/HEVC with hwdec

### Phase 5: Library and UI
- Library grid with thumbnails (mpv `screenshot-to-file`)
- Playlists and slideshow timer, friendly monitor names (DisplayConfig API)

### Phase 6: Reliability
- Explorer restart: hidden top-level window listens for `RegisterWindowMessage("TaskbarCreated")`, then `DesktopHost.Locate` again and re-attach
- Sleep/resume, GPU driver reset, crash recovery
- Log every handle `DesktopHost` finds
- Optional: player in a separate process for crash isolation

### Phase 7: Packaging
- Velopack installer + auto-update, ship `libmpv-2.dll`, optional code signing

### Phase 8: Extras
- WebView2 web/shader wallpapers, mouse-interactive wallpapers (low-level mouse hook forwarding)
- Audio-reactive visuals (WASAPI loopback), hotkeys, per-app pause rules
