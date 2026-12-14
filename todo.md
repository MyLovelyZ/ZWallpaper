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
2. [x] **Images as wallpaper**: fill / fit / stretch / center / tile. Plus layouts for videos and pictures:
   different on each display, the same on all, or one across all displays (fill = cut, stretch = squeeze).
3. [x] **Music**: your own songs or folders of them, in the background, round and round (volume, shuffle,
   next song). A song plays to its end before the next. The video's own sound stays a separate option.
4. [ ] **Library** of your wallpapers with thumbnails, instead of browsing for files each time.
5. [x] **Playlists and slideshows**: videos, pictures and folders taking turns every 10 s … 24 h or as each
   video ends; shuffle, Next, and they resume where they were after a restart.
6. [ ] "High quality" video option for strong GPUs (mpv's default scalers instead of `profile=fast`).
7. [x] Friendly monitor names ("Lenovo Legion 27Q-10" under the display number), the refresh rate and the fastest one the display can do, and a preview of each display's wallpaper in the displays map.
8. [x] **Sleep while chosen apps are open** (Blender, games…): every video unloaded at once with its last
   frame left on the desktop, music paused, no window checks, Efficiency mode. Found by program file name:
   a process list every 2 s while none is open, then a wait on the process itself (no polling) until it exits.

## Ideas for later
- [ ] Web and shader wallpapers (WebView2)
- [ ] Wallpapers that react to the mouse
- [ ] Audio-reactive visuals (react to music playing on the PC)
- [ ] Hotkeys (pause, next wallpaper)
- [x] Per-app pause rules: done as "Sleep while these apps are open" (see 8 above)
