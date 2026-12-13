# Licences

ZWallpaper is free, open-source software: you can redistribute it and/or modify it under the
terms of the **GNU General Public License, version 3 or (at your option) any later version**.
See `LICENSE.txt`. It comes with ABSOLUTELY NO WARRANTY.

## Third-party software in ZWallpaper

### libmpv (`libmpv-2.dll`)
- mpv: https://mpv.io, source code: https://github.com/mpv-player/mpv
- Windows build: https://github.com/shinchiro/mpv-winbuild-cmake (build 20261210). The build
  scripts there list the exact source version of every library inside the DLL.
- Statically linked into the same DLL: FFmpeg (https://ffmpeg.org) and the libraries it and mpv
  use (libplacebo, libass, FreeType, HarfBuzz, FriBidi, zlib and others).
- Licence: GNU GPL, version 2 or later (this build includes GPL parts), distributed here under
  GPL version 3, the same terms as ZWallpaper. See `LICENSE.txt`.

### .NET runtime, WPF and Windows Forms
- https://github.com/dotnet/runtime, https://github.com/dotnet/wpf, https://github.com/dotnet/winforms
- Licence: MIT. Copyright (c) .NET Foundation and Contributors.

### Velopack (installer and updater)
- https://github.com/velopack/velopack
- Licence: MIT. Copyright (c) Velopack Ltd.
