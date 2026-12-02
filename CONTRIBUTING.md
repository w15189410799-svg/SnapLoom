# Contributing to SnapLoom / 贡献指南

Thank you for your interest in contributing to **SnapLoom**!  
感谢你关注并参与 **SnapLoom** 开源项目！为保持极速启动、低内存驻留与长期可维护性，请在提交 Pull Request 前阅读以下工程规范。

---

## 1. Development Environment / 开发环境

- **OS**: Windows 10 / 11 (`x64` or `ARM64`)
- **SDK**: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`8.0.400+`)
- **Shell**: PowerShell 7 (`pwsh`)

Clone and run locally:

```powershell
git clone https://github.com/w15189410799-svg/SnapLoom.git
cd SnapLoom
dotnet run --project src/ScreenshotApp.App.Windows/ScreenshotApp.App.Windows.csproj
```

---

## 2. Branch & Pull Request Workflow / 分支与提交规范

1. **Never commit directly to `main`** — branch off the latest `main`:
   - Feature: `feat/<short-slug>`
   - Bug fix: `fix/<short-slug>`
   - Maintenance / docs: `chore/<short-slug>`
2. Keep PRs focused, clean, and accompanied by unit tests (`xUnit`) covering new behavior or bug regressions.
3. **Mandatory Quality Gate (提交 PR 前必跑全绿)**:

```powershell
pwsh -File ./check.ps1
```

`check.ps1` automatically verifies:
- Architecture isolation guard (`Core` & `Platform.Abstractions`)
- Zero-warning build (`dotnet build`)
- Full unit test suite (`dotnet test`)
- Code formatting (`dotnet format --verify-no-changes`)

---

## 3. Architecture & Engineering Red Lines / 架构红线

All contributions must strictly respect these boundaries:

- **Pure Core & Abstractions Isolation**: `ScreenshotApp.Core` and `ScreenshotApp.Platform.Abstractions` target pure `net8.0` and **must never reference** WPF, WinForms, Win32 APIs, or `System.Drawing`.
- **Zero Resource Leaks (`LiveDIBs = 0`)**: Every GDI / DIBSection resource must be deterministically released when exiting capture, scrolling, or pinning sessions.
- **Native Win32 Clipboard & High-DPI Integrity**: Clipboard writes must use native Win32 `OpenClipboard` (do not reintroduce `OleSetClipboard`); 150% DPI overlay bounds must preserve `Math.BitIncrement` protection to prevent 1px gaps.
- **No Heavy UI Frameworks or Bundled Models**: Keep the UI 100% native WPF with zero third-party UI libraries (`SettingsWindow` is created lazily on demand and fully unsubscribed/destroyed on close). Never bundle `onnxruntime.dll` or `.onnx` model weights into the main release package — verify with:

```powershell
pwsh -File ./publish.ps1 -NoZip -SkipChecks
```

---

## 4. Contributing Community Offline OCR Language Packs (`pack.json`)

SnapLoom automatically discovers community PP-OCR ONNX language packs placed under `%LOCALAPPDATA%\ScreenshotApp\ocr-packs\packs\<pack-id>\` (reusing the shared `runtime\` directory without code changes).

Create a folder with your `det` / `rec` ONNX models, dictionary file, and `pack.json`:

```json
{
  "id": "korean-v5",
  "displayName": "Korean PP-OCRv5",
  "languages": "ko,en",
  "preset": "PPOCRv5",
  "detFile": "ch_PP-OCRv5_det_mobile.onnx",
  "recFile": "korean_PP-OCRv5_rec_mobile.onnx",
  "dictFile": "korean_dict.txt"
}
```

### Security & Schema Rules
- `id`: lowercase ASCII `[a-z0-9_-]{1,48}`, must not collide with reserved IDs (`v6-tiny`, `v5-mobile`, `runtime`).
- `preset`: only `"PPOCRv6Tiny"` or `"PPOCRv5"` is accepted.
- `detFile` / `recFile` / `dictFile`: flat file names only — path separators (`/` or `\`) and `..` are rejected.
- Only distribute models under GPL-3.0-compatible open licenses (such as Apache-2.0 or MIT) and provide SHA-256 checksums when sharing links in Issues / Discussions.

---

## 5. License / 开源协议

By contributing to SnapLoom, you agree that your contributions will be licensed under the **GNU General Public License v3.0 (GPL-3.0)**. See [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
