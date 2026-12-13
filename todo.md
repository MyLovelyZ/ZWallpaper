# ZWallpaper to-do

The bigger plan is in [docs/ROADMAP.md](docs/ROADMAP.md). How to build a release: [README](README.md#build-a-release-exe--installer).

## Before a public release
- [x] **Licence:** open source under GPL-3.0-or-later ([LICENSE](LICENSE)), which also covers the
  bundled GPL libmpv. Both ship inside the app.
- [ ] **Put the code on GitHub as a public repo.** The GPL needs the source to be available to
  anyone who gets the app, and GitHub Releases is a free place for the installer.
- [ ] **Code signing.** Without it, Windows SmartScreen warns "unknown publisher" on download.
  Free for open-source projects: SignPath Foundation (signpath.org). Then:
  `.\tools\publish.ps1 -SignParams '...'`
- [ ] **Auto-update.** Add Velopack's `UpdateManager` (reading GitHub Releases) to the app and a
  "Check for updates" item in the tray menu.
- [ ] **Test on a clean PC** (Windows Sandbox or a VM): install, upgrade to a newer version, uninstall.
  Also Windows 10 (older desktop layout).
- [ ] **Hand tests still missing:** Explorer restart, plugging/unplugging a monitor, sleep and
  resume, Start with Windows at sign-in.
- [ ] "Open log folder" button (or "Copy log") so users can send logs with bug reports.
- [ ] Automated tests for the engine (start/stop/reconcile, pause rules).
- [ ] Smaller download: libmpv is most of the ~120 MB installer; try a slimmer build.
- [ ] Choose the publisher name shown in the installer and Windows Settings > Apps
  (`--packAuthors` in [tools/publish.ps1](tools/publish.ps1), currently "ZWallpaper").

## Next features (in this order)
1. [ ] **Pause on battery / power saver / screen off.** Saves battery on laptops.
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
