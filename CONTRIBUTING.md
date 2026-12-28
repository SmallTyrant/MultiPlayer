# Contributing to MultiPlayer

Thank you for your interest in contributing to MultiPlayer!

## Development Guidelines

1. **Architecture Separation:** Keep domain models, state machines, and policies in `MultiPlayer.Core` (UI-free), native interop/process orchestration in `MultiPlayer.Engine`, and WinUI 3 XAML/UI bindings in `MultiPlayer.App`.
2. **Resource Safety:** All async I/O, external processes (`yt-dlp`), native handles (`libmpv`), and `WebView2` instances must support `CancellationToken` and clean `IDisposable` / `IAsyncDisposable` disposal without blocking the UI thread.
3. **No Proprietary/Copied Assets:** Do not commit trademarked icons, third-party assets, or large binary files (`libmpv-2.dll`, `yt-dlp.exe`). Use `scripts/fetch-third-party.ps1` and `third_party/versions.json`.
4. **Verification Before PR:**
   - Run `dotnet build MultiPlayer.sln -c Release -p:Platform=x64` with 0 warnings and 0 errors.
   - Run `dotnet test tests\MultiPlayer.Core.Tests\MultiPlayer.Core.Tests.csproj -p:Platform=x64` and ensure all tests pass.
   - Add unit tests for any new `LayoutGridModel`, `AudioMixerPolicy`, parser, or engine behavior.

## License

By contributing, you agree that your contributions will be licensed under the **GNU General Public License v3.0** (`LICENSE`).
