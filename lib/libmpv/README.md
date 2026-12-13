# libmpv

The PoC needs `libmpv-2.dll` (64-bit) in this folder. It is not committed (≈100 MB).

1. Open the shinchiro builds: https://github.com/shinchiro/mpv-winbuild-cmake/releases
2. Download the newest `mpv-dev-x86_64-<date>-git-<hash>.7z`.
   (The `-v3` variant needs an AVX2 CPU. Any CPU from 2015 onwards has it, but the plain build always works.)
3. Extract `libmpv-2.dll` from the archive into this folder. Windows' built-in `tar` can read .7z:
   ```
   tar -xf mpv-dev-x86_64-....7z -C lib/libmpv libmpv-2.dll
   ```
4. Rebuild. The PoC project copies the DLL next to the .exe automatically.
