# ZWallpaper to-do

The bigger plan is in [docs/ROADMAP.md](docs/ROADMAP.md). How to build a release: [README](README.md#build-a-release-exe--installer).

## Before a public release
- [x] **Licence:** open source under GPL-3.0-or-later ([LICENSE](LICENSE)), which also covers the
  bundled GPL libmpv. Both ship inside the app.
- [x] **Code on GitHub as a public repo:** https://github.com/MyLovelyZ/ZWallpaper (releases there too).
- [ ] **Code signing (needs the maintainer).** Without it, Windows SmartScreen warns "unknown publisher"
  on download. Free for open-source projects: apply at SignPath Foundation (signpath.org) with the
  GitHub repo. Once they issue the certificate: `.\tools\publish.ps1 -SignParams '...'`
- [x] **Auto-update.** Velopack `UpdateManager` reads GitHub Releases (pre-releases included): checks
  30 s after start and every 12 h (option in the window), downloads in the background, then a tray
  notification. "Restart to update" in the tray menu and window, or it installs on Exit / next start.
  A second launch while running never installs it (that would kill the running copy).
- [~] **Install tests.** Done on the dev PC (Windows 11 Home has no Windows Sandbox): clean install,
  uninstall while running (folder, Apps entry, shortcuts and Start with Windows entry all removed,
  settings kept), reinstall, and update to a newer GitHub release via "Restart to update".
  Still open: a truly clean PC or VM, and Windows 10 (older desktop layout).
- [ ] **Hand tests still missing:** Explorer restart, plugging/unplugging a monitor, sleep and
  resume, Start with Windows at sign-in. (The engine's side of Explorer restart and monitor
  unplug is covered by the automated tests, with a fake desktop.)
- [x] "Open log folder" button in the window.
- [x] Automated tests for the engine: [tests/ZWallpaper.Tests](tests/ZWallpaper.Tests) (start/stop/reconcile,
  monitor unplug, Explorer restart, every pause rule, unloading). `dotnet test`; the release script runs them.
- [x] Smaller download: 130 → 116 MB by dropping Windows Forms (the tray icon is plain Win32 now).
  Measured: libmpv is 49 MB of the compressed installer, the bundled .NET runtime ~65 MB. Every
  prebuilt libmpv is about the same size. Next step if needed: use the shared .NET runtime
  (~50 MB installer, but Setup then has to install .NET with an admin prompt on PCs without it).
- [x] Publisher name: "MyLovelyZ" (`--packAuthors` in [tools/publish.ps1](tools/publish.ps1)).

## Next features (in this order)
1. [x] **Pause on battery / Energy Saver / screen off.** Options in the window, on by default.
2. [ ] **Images as wallpaper**, per display: fill / fit / stretch / center / tile.
3. [ ] **Music**: a playlist playing alongside an image or a muted video (volume, shuffle).
4. [ ] **Library** of your wallpapers with thumbnails, instead of browsing for files each time.
5. [ ] **Playlists and slideshows**: switch wallpaper every N minutes.
6. [ ] "High quality" video option for strong GPUs (mpv's default scalers instead of `profile=fast`).
7. [ ] Friendly monitor names ("Lenovo L27q" instead of "Display 1").

## Ideas for later
- [ ] Web and shader wallpapers (WebView2)
- [ ] Wallpapers that react to the mouse
- [ ] Audio-reactive visuals (react to music playing on the PC)
- [ ] Hotkeys (pause, next wallpaper)
- [ ] Per-app pause rules ("always pause while Photoshop is open")
