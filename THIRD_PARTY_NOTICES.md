# Third-Party Notices & Licenses

This repository contains original source code licensed under the **GNU General Public License v3.0** (`LICENSE`). Third-party native binaries are **not** committed to Git and must be downloaded separately via `scripts/fetch-third-party.ps1` (pinned in `third_party/versions.json`).

## Runtime & Build Dependencies

1. **libmpv (`mpv-player/mpv`, Windows builds by `shinchiro/mpv-winbuild-cmake`)**
   - Website: https://mpv.io/ / https://github.com/shinchiro/mpv-winbuild-cmake
   - Pinned Upstream Build & Corresponding Source / Build Scripts: https://github.com/shinchiro/mpv-winbuild-cmake/releases/tag/20261210
   - License: **GPL-2.0-or-later / LGPL-2.1-or-later** depending on build configuration.
   - Note: Standard `shinchiro` prebuilt `libmpv-2.dll` binaries include GPL-licensed FFmpeg/codec components. Distributing prebuilt binaries bundled with GPL `libmpv-2.dll` is subject to GPLv3 terms.

2. **yt-dlp (`yt-dlp/yt-dlp`)**
   - Website: https://github.com/yt-dlp/yt-dlp
   - License: **The Unlicense** (standalone Windows executable bundles CPython, OpenSSL, and certifi under their respective open-source licenses).
   - Users are solely responsible for complying with YouTube's Terms of Service and applicable copyright laws.

3. **Holodex API v2 (`HolodexNet/Holodex`)**
   - Documentation: https://docs.holodex.net/
   - Access requires a user-generated `X-APIKEY` header for API v2 endpoints. Users must abide by Holodex's API guidelines and rate limits.

4. **Microsoft Windows App SDK (WinUI 3) & Microsoft Edge WebView2**
   - License: Microsoft Software License Terms / MIT (restored via NuGet).
   - UI icons use built-in Windows system glyphs (`Segoe Fluent Icons`).

5. **CommunityToolkit.Mvvm**
   - Website: https://github.com/CommunityToolkit/dotnet
   - License: **MIT License** (restored via NuGet).

6. **xUnit.net**
   - Website: https://xunit.net/
   - License: **Apache-2.0 License** (test dependency, restored via NuGet).
