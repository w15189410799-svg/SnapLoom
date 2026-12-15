# SnapLoom

[简体中文](README.md) | English

![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6?style=flat-square)
![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square)
![Version](https://img.shields.io/badge/Version-v2.0.0-00A8FF?style=flat-square)
![License](https://img.shields.io/badge/License-GPL--3.0-22C55E?style=flat-square)

**SnapLoom** is an open-source, **100% local offline**, ultra-fast and low-memory static & dynamic screen capture studio for **Windows** (**v2.0.0**).  
Built around crisp native screenshot ergonomics and pixel-accurate high-DPI alignment, SnapLoom unifies **Zero-FFmpeg Native Dynamic Screen Recording (MP4 / GIF)**, a **Multi-Capture Staging Queue** (paste multiple images at once via `Ctrl+V`, smart collage with one-click beautify frame, or Coding Agent `@path` export), **Dual-Mode Scrolling Capture**, **Dual-Track Multi-Language Offline OCR & Smart Redaction**, **Step Counter / Spotlight / Loupe Async Communication Tools**, a **Live Pinboard Studio**, **Multi-Format Export (PNG / JPEG / Lossy WebP), Safe Filename Templates & `Ctrl+Shift+S` Silent Quick-Save**, **Custom Local CLI Post-Processing Pipelines & Lightweight Local MCP Bridge**, a **Privacy-First Zero-SQLite Local Capture History Library**, and a **Zero-Dependency 7-Tab Native Dark Settings Center** — with zero ads, zero telemetry, zero login, and zero bundled FFmpeg, model, or SQLite bloat.

---

## Key Features (v2.0.0)

### 1. Ultra-Fast Capture, High-DPI 1:1 Alignment & Vector Annotations
- **Sub-50ms Warm Activation**: Resides quietly in the system tray with a customizable global hotkey (default `F1`); median GDI `SRCCOPY` capture `< 30ms` and warm overlay wake-up `~11ms`.
- **Per-Monitor High-DPI 1:1 Precision**: Per-monitor `PerMonitorV2` overlay windows with `Math.BitIncrement` logical bounds guard eliminate 150% DPI 1px edge gaps and blur; physical `PixelRect` serves as the single source of truth.
- **DWM Window Snapping & Pixel Magnifier**: Automatically snaps to visible top-level windows in Z-order (excluding drop shadows) without distracting full-screen outlines on empty desktop; pixel loupe supports `HEX` / `RGB` toggling and one-key copy.
- **10 Grouped Annotation Tools + Select Tool (`V`)**:
  - **Select (`V`)**: Pick and edit existing vector annotations (move, recolor, restyle, renumber steps, resize loupe & move source anchor, `Delete`) while preserving exact Z-order;
  - **Shapes (`1`)**: Rectangle, rounded rectangle, and ellipse (stroke or fill, `Shift` constrains proportions);
  - **Lines (`2`)**: Arrow and straight line supporting single-drag segments and multi-point **polylines / polyline arrows** (`Shift` locks 45°, `Backspace` removes last vertex);
  - **Pen (`3`) · Highlighter (`4`) · Mosaic (`5`) · Text (`6`) · Eraser (`7`)**: Dual brush/rectangle modes for highlighter, mosaic, and eraser; eraser supports non-penetrating protection, localized damage locking, and full-object erase; full operation-level `Ctrl+Z` / `Ctrl+Y` undo/redo;
  - **Step Counter (`8`) · Spotlight Focus (`9`) · Circular Loupe (`0`)**: Click to stamp auto-incrementing numbered badges or drag for directional callout tails; Spotlight punches multiple bright zones through a unified dimmed mask; Loupe provides `1.5× / 2× / 3×` zoom with in-place & offset tangent callout modes sampled strictly from the post-redaction pixel layer across both overlay and live pin editing.

### 2. Multi-Capture Staging Queue
- **Uninterrupted Multi-Shot Capture**: Press `Space` in capture selection, click **Enqueue** after scrolling capture, or press `Space` on a live pin to stage images to disk and immediately restore focus. A non-activating **floating queue dock** appears on the screen edge with drag-to-reorder, per-item deletion, and quick clear.
- **3 One-Click Delivery Modes**:
  1. **Multi-Image Clipboard (`CF_HDROP`)**: Native Win32 `OpenClipboard` delivery so one `Ctrl+V` pastes all N separate images into WeChat, Feishu/Lark, web AI chats, or desktop apps.
  2. **Smart Collage & Beautify Frame**: Automatically renders high-resolution composites in **Vertical**, **Horizontal**, or **2-Column Grid** layouts with optional `① ② ③` step badges, optional default beautify framing, and direct **"Collage & Beautify..."** preview tweaking.
  3. **Copy Paths for Coding Agents**: Copies local absolute paths as a **newline list** or **`@path1 @path2`** mentions ready for CLI/IDE coding agents.

### 3. Dual-Mode Robust Scrolling Capture
- **Click-Through Frame & Non-Activating Controls**: Press `L` (or click the scrolling icon) to unfreeze the screen into a scrolling session with an outward hollow click-through border (`WDA_EXCLUDEFROMCAPTURE` prevents self-capture) and a non-activating live preview/control panel.
- **Automatic + Manual Dual Modes**: Native Win32 `SendInput` auto-scrolling with real-time overlap stitching, plus full manual mouse-wheel or scrollbar capture for virtualized lists, terminals, and remote desktops.
- **3 Speed Presets & Safety Guards**: Switch between `Slow / Normal / Fast` live (persisted across sessions); automatically excludes scrollbars and sticky headers/footers, brakes automatically when moving the mouse away, pauses at page bottom, and caps total dimensions against OOM. Send results directly to the staging queue, pinboard, file, or clipboard.

### 4. Dual-Track Multi-Language Offline OCR & Zero-Popup Smart Redaction
- **Dual-Track Engine with Shared `runtime\` (Zero Main-Package Bloat)**:
  - **Built-In System Fallback (`Windows.Media.Ocr`)**: Zero bundled models or `onnxruntime.dll` — offline text extraction works out of the box.
  - **Out-of-Process High-Accuracy OCR (`OcrWorker`)**: Stores a single shared runtime (`onnxruntime.dll` fetched on demand via HTTP `206 Range` + orientation classifier) under `%LOCALAPPDATA%\ScreenshotApp\ocr-packs\runtime\`. Includes two Apache-2.0 official packs — **`PP-OCRv6 Tiny` (ZH/EN fast, ~6–13 MB)** and **`PP-OCRv5 Mobile` (ZH/JA/EN/Hant, ~21–27 MB)** — plus zero-code community `pack.json` plugin discovery and generic $N$-column table layout reconstruction. The isolated worker auto-exits after `45s` idle (guarded by Win32 Job Object), keeping main-process idle RAM delta at **`0.00 MB`**.
- **5-Layer Anti-False-Positive Local Smart Redaction (`M`)**:
  - Detects API keys/secrets/passwords, emails, Mainland China mobile numbers, non-loopback IPv4 addresses, 18-digit resident IDs, and optional strict account/ops fields — 100% offline.
  - Hover any auto-redacted block for a non-leaking category badge and click once to dismiss it (`Ctrl+Z` restores); hold `Alt` to peek at underlying text in preview while **export baking strictly ignores peek state** to guarantee zero accidental leaks.

### 5. Live Pinboard & Desktop Visual Studio
- **Fluid Floating Controls**: Pin from selection or clipboard (`F3`), adjust opacity with `Ctrl+Wheel`, toggle click-through (`T`, with global safety escape `Alt+F3`), double-click to collapse into a compact thumbnail capsule, rotate 90° (`R`), and flip horizontally (`H`).
- **Same-Edge Aggregation & Preview Drawer**: Dock pins to physical outer monitor edges (never snapping to multi-monitor seams), hover the aggregated edge handle to reveal a thumbnail drawer, and save/restore local workspace snapshots (auto-restore defaults to off for privacy).
- **In-Place Editing, One-Click Beautify Frame, Dual-Pin Diff & Pixel Ruler**:
  - Press `E` for **non-destructive in-place vector annotation (including Step Counter `8`, Spotlight `9` & Loupe `0`) & smart redaction** on any live pin;
  - Press `B` (available directly from capture selection, live pins, and the history gallery) to launch the **One-Click Beautify Frame Preview** with 8 curated gradient/solid backgrounds, 4 padding & corner-radius presets, soft/deep shadows, Auto/`16:9`/`4:3`/`1:1` aspect ratios, and an adaptive light/dark minimal Mac-dots window header — rendering from the latest annotated/redacted composite with one-key copy (`Ctrl+C`), enqueue (`Space`), Save As (`Ctrl+S`), or Quick-Save (`Ctrl+Shift+S`), persisted preferences, and zero idle RAM after close;
  - Press `D` to open the **Dual-Pin Compare Window** featuring **Curtain Wipe / Pixel Diff Heatmap / Overlay Blend**;
  - Press `M` for **pixel distance measurement & color sampling**; press `O` for instant offline OCR extraction.

### 6. Custom Local CLI Pipeline & Lightweight Local MCP Bridge
- **Custom Local CLI Post-Processing Pipeline**: Structured `Executable + ArgumentList` invocation (never concatenated via `cmd.exe /c`) backed by Win32 Job Object process-tree cleanup and concurrency throttling. Supports safe placeholders `{file}`, `{files}` (standalone argument expansion), `{dir}`, `{window}`, `{ocr}`, `{ocr_file}`, and `{meta_file}` with hard **BatBadBut (CVE-2024-24576)** guards. Zero UI entry clutter when no action is enabled; includes built-in templates and isolated **Test Run** in Settings (never touches your clipboard or staging queue).
- **Lightweight Local MCP Bridge (Model Context Protocol)**: Standalone pure `net8.0` `mcp\SnapLoom.Mcp.exe` (0 NuGet dependencies, no SkiaSharp/WPF/history store, `mcp\` folder strictly **≤ 1.0 MB**) talking to the main app over a same-user-SID Named Pipe. **Both toggles default to OFF (`0.00 MB` idle delta)** and never read unstaged screenshots, system clipboard, or your local capture history. Exposes 3 high-value atomic tools:
  1. `list_staged_captures`: Text-only metadata for staged queue items (zero-image token safety);
  2. `get_capture_context`: On-demand downsampled image (`≤ 1568px` long edge, `≤ 512 KB`) and offline OCR text;
  3. `request_user_capture`: Disabled by default; shows a non-activating confirmation capsule requiring manual approval and user region selection, with cooldowns, 5-minute circuit-breaker silence, and a 20-entry in-memory audit log.

### 7. Privacy-First Lightweight Local Capture History
- **Zero SQLite & `0.39ms` Multi-Term Instant Search**: Stored locally under `%LOCALAPPDATA%\ScreenshotApp\history\` using atomic single-file `index.json` replacement (with automatic `.bak` fallback), lossless PNG originals, pre-generated `320px` JPEG thumbnails, and 10-minute SHA-256 deduplication. Enforces dual LRU caps (default `100 items / 150 MB`, pinned favorites protected), zero SQLite native/managed libraries, bounded `1.5s` shutdown flush, and `0.00 MB` idle memory delta.
- **5-Layer Privacy Guardrails & Honest Boundaries**:
  - **No Unredacted Originals Left Behind**: Pinned captures bake annotations/redactions before persistence; secondary redaction exports atomically rotate the stored image and clear stale OCR; OCR text extracted from unredacted pixels during Smart Redaction is **never written to the search index**;
  - **Strict MCP Isolation**: The MCP bridge has zero history tools and zero access to the local history store;
  - **Sensitive Window Auto-Skip**: Non-admin process inspection automatically skips password managers (KeePass, 1Password, Bitwarden, etc.), credential prompts, and Edge / Firefox private windows, with an honest disclosure that **Chrome / Brave do not expose incognito state once a webpage opens** — paired with one-click tray **Pause History (15 min)** and custom excluded processes in Settings.
- **Keyboard-First Dark History Gallery**: Lazily instantiated and thoroughly torn down on close; auto-focuses multi-term search with filter chips (`All / Pinned / Redacted / Has Text`) and zero-loop one-key replay: Copy (`Enter`/`Ctrl+C`), Save As (`Ctrl+S`) / Quick-Save (`Ctrl+Shift+S`), Pin (`F3`), Enqueue (`Space`), Beautify (`B`), On-Demand OCR (`O`), Custom CLI Action, Pin Favorite (`P`), Reveal in Explorer, and inline-confirmed Wipe All.

### 8. Multi-Format Export, Safe Filename Templates & Silent Quick-Save
- **Zero-Bloat Multi-Format Encoding**: Pure Core SkiaSharp export supporting **PNG (lossless default)**, **JPEG (`50%–100%`)**, and **fast lossy WebP (safely capped at `95%` for instant response)**; Save As honors the final path extension strictly while keeping local history originals 100% lossless PNG.
- **Safe Filename Templates & Collision-Free Writes**: Supports `{yyyy}`, `{MM}`, `{dd}`, `{HH}`, `{mm}`, `{ss}`, `{yyyyMMdd}`, `{HHmmss}`, `{window}`, `{w}`, `{h}` with live Settings preview; automatically strips invalid characters, collapses dangling separators on empty `{window}`, blocks path traversal and Windows reserved device names, and writes unique `_1 / _2` suffixes atomically via `FileMode.CreateNew`.
- **Full-Chain Silent Quick-Save**: Press `Ctrl+Shift+S` across selection overlay, live pins, beautify preview, dual-pin compare, and the history gallery — or `Shift + Click Save` on the non-activating scrolling capture panel — to save directly without dialogs; optional **Auto-save silently on copy** (off by default; never triggers on history gallery replays or text-only copies).

### 9. Zero-FFmpeg Native Ultra-Lightweight Dynamic Screen Recording (MP4 / GIF · v2.0.0)
- **One-Key Region Recording & Capture-Excluded Stealth UI**: Press `R` (or click the Record button) in capture selection to launch native WGC 1:1 physical-pixel region recording (even-aligned, silent yellow-border suppression on Windows 11). Both the hollow click-through border and the non-activating (`WS_EX_NOACTIVATE`) floating control bar apply `WDA_EXCLUDEFROMCAPTURE` so they never leak into recordings, with quick `MP4 / GIF` and cursor toggles in Ready state.
- **Native MediaFoundation H.264 MP4 & Pure Managed Two-Pass GIF**:
  - **MP4 (H.264)**: Zero-NuGet pure COM/vtable `IMFSinkWriter` with 16-bit fixed-point **BT.709** color conversion and dual-side color tags (zero BT.601 color shift), lightweight **`moov` FastStart** relocation for instant web playback, automatic hardware-to-software MFT fallback, and friendly Windows N/KN missing Media Feature Pack guidance with one-click GIF fallback;
  - **GIF (High Quality, Low Peak RAM)**: Pure managed streaming two-pass encoder (incremental 33³ Wu histogram during capture, 255+1 optimal palette + error-threshold adaptive Bayer 4×4 dithering + AVX2 SIMD dirty-rect + zero-allocation hash LZW on stop) producing speckle-free static backgrounds with low peak memory.
- **Short-Lived `--recorder-worker` Process Isolation**: Reuses the main app directory's WinRT DLLs (zero duplicated bloat) under a Win32 `ChildProcessJobObject` guard and exits immediately after each recording so the OS kernel reclaims 100% of closed-source GPU driver handles, maintaining **`0.00 MB`** idle RAM delta and `MediaResourceTracker == 0`.
- **Pure `CF_HDROP` Delivery & History Isolation**: Writes only a file drop list (never mixing `CF_DIB`/PNG) so `Ctrl+V` pastes directly as an animated GIF or video into WeChat, Feishu/Lark, GitHub, and Discord, paired with a draggable completion capsule and compatible CLI pipeline triggers (`CustomActionMediaScope` blocks feeding recordings into OCR actions). Physically isolated from the static image history store so it never consumes the 150 MB LRU quota.
- **Focused Scope**: v2.0.0 focuses strictly on crisp silent dynamic screen capture (no system/microphone audio track).

### 10. Native 7-Tab Dark Settings Center & Low-Memory Footprint
- **Zero Third-Party UI Packages & Lazy Lifecycle**: Strictly keeps 7 clean tabs — General & Hotkeys (live recorder, bidirectional conflict guard & per-hotkey in-place conflict retry), **Capture & Export** (staging collage & beautify toggle, scrolling speed, multi-format/quality/filename template preview, quick-save folder, plus full MP4/GIF recording preferences with on-demand lazy H.264 hardware/software probing), Live Pinboard Studio, Privacy & History, Offline OCR Engine, Pipeline & MCP (including `CustomActionMediaScope` editing), and About & Open Source. Created lazily on demand and fully unsubscribed/destroyed on close (`0.00 MB` idle delta).
- **Deterministic Resource Hygiene**: Releases all GDI / DIBSection handles on session exit (`LiveDIBs = 0`), reclaims warm overlays after configurable idle minutes, and supports seamless elevated ↔ standard restart with hotkey handoff and per-user startup registration.

---

## Keyboard Shortcuts

| Context | Shortcut / Action | Description |
| :--- | :--- | :--- |
| **Global** | `F1` (customizable) / `F3` | Start screen capture / Pin clipboard image to desktop |
| **Global** | `Shift+F3` / `Alt+F3` | Toggle visibility of all pins / Disable click-through on all pins |
| **Global** | Left-click / Right-click tray icon | Capture immediately / Open slim tray menu (History, Pause 15 min / Clear, Pinboard, OCR Engine, Settings, Privilege Switch, Exit) |
| **History (Optional)** | Unbound by default (e.g. `Ctrl+Shift+H` in Settings) | Summon the local capture history gallery from anywhere (zero key-grabbing by default) |
| **Selection** | Hover click / Drag / `Arrows` (`Ctrl` ×10) | DWM window snap / Free region / `1px` and `10px` fine nudging |
| **Color Picker** | `C` / `Shift` (before selection) | Copy pixel color & exit / Toggle `HEX` and `RGB` |
| **Delivery** | Double-click / `Enter` / `Ctrl+C` / `Space` / `Ctrl+S` / `Ctrl+Shift+S` / `B` / `F3` | Copy image / Enqueue / Save As / Silent Quick-Save / Direct Beautify / Pin in place |
| **Redaction & OCR** | `M` / `O` (selection active) | `M` one-click offline smart redaction; `O` offline OCR text extraction to clipboard |
| **Redaction Tweak** | Click auto-redacted block / Hold `Alt` | Dismiss single block (`Ctrl+Z` restores); hold `Alt` to peek at preview (exports remain 100% redacted) |
| **Scrolling** | `L` (selection active) | Launch dual-mode scrolling capture (`Slow/Normal/Fast`, auto-brake, enqueue/pin/save/`Shift+Click` quick-save/copy) |
| **Recording** | `R` (selection active) | Start zero-FFmpeg native region recording (MP4/GIF); floating stealth bar toggles format/cursor, delivers pure `CF_HDROP` + draggable capsule |
| **Annotations** | `V` · `1`–`9` · `0` | `V` Select · `1` Shapes · `2` Line/Polyline · `3` Pen · `4` Highlighter · `5` Mosaic · `6` Text · `7` Eraser · `8` Step Counter · `9` Spotlight · `0` Loupe |
| **Annot. Helpers** | `Shift` / `Backspace` / `Delete` / `Ctrl+Z` & `Ctrl+Y` | Constrain shape/angle / Pop polyline vertex / Delete selected / Undo & Redo |
| **Cancel** | Right-click / `Esc` | Right-click steps back cleanly; `Esc` exits capture immediately |
| **Live Pin** | Drag / Wheel / `Ctrl+Wheel` / `Ctrl+0` / Double-click | Move / Zoom / Opacity / Reset 100% / Collapse or expand thumbnail |
| **Live Pin Pro** | `T` / `R` / `H` / `E` / `B` / `M` / `D` / `O` / `Space` | Click-through / Rotate 90° / Flip H / In-place annotate & redact / Beautify frame / Pixel ruler / Dual-pin diff / OCR / Enqueue |
| **Live Pin Output** | `Ctrl+C` / `Ctrl+S` / `Ctrl+Shift+S` / Middle-click & `Esc` & `×` | Copy pin / Save As / Silent Quick-Save / Close pin |
| **History Gallery** | `Enter` & `Ctrl+C` / `Ctrl+S` / `Ctrl+Shift+S` / `F3` / `Space` / `B` / `O` / `P` / `Delete` / `Esc` | Copy / Save As / Quick-Save / Pin / Enqueue / Beautify / On-demand OCR / Pin favorite / Delete / Clear search or close |

---

## Architecture Overview

```text
src/
├── ScreenshotApp.Platform.Abstractions   # Pure net8.0 contracts (IOcrService, Recording IPC, PixelRect) — zero Windows/WPF deps
├── ScreenshotApp.Core                    # Pure net8.0 + SkiaSharp: selection, vector annotations, smart redaction & N-col OCR layout, scrolling stitcher, queue/collage, BT.709 NV12 / two-pass GIF / MP4 FastStart codecs, pinboard & settings models
├── ScreenshotApp.Platform.Windows        # net8.0-windows10.0.19041.0: GDI capture, WGC region capture & pure-vtable MediaFoundation H.264 encoder, dual-track OCR router & 206 Range pack manager, DWM snap, OpenClipboard, SendInput, hotkeys & tray
├── ScreenshotApp.OcrWorker               # Pure net8.0 isolated high-accuracy OCR worker (published to ocr-worker\, shares runtime\, 45s idle exit)
├── ScreenshotApp.Mcp                     # Pure net8.0 zero-NuGet MCP stdio bridge (published to mcp\SnapLoom.Mcp.exe, strictly <= 1 MB)
└── ScreenshotApp.App.Windows             # Zero-dependency native WPF shell (plus WPF-free short-lived --recorder-worker entrypoint): PerMonitorV2 overlay, scrolling/recording stealth frame & control bar, queue dock, live pinboard studio & 7-tab dark settings center
tests/
├── ScreenshotApp.Core.Tests              # Pure Core algorithms & state machine unit tests
├── ScreenshotApp.Platform.Windows.Tests  # Windows platform & atomic OCR pack management tests
└── ScreenshotApp.App.Windows.Tests       # WPF STA interaction, live pinboard & settings center tests
```

---

## Build, Verification & Portable Packaging

### Prerequisites
- Windows 10 / 11 (`x64` or `ARM64`)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`8.0.400+`)
- PowerShell 7 (`pwsh`)

### Run Locally
```powershell
dotnet run --project src/ScreenshotApp.App.Windows/ScreenshotApp.App.Windows.csproj
```

### Full Quality Gate (Architecture Guard + 0-Warning Build + Unit Tests + Format Check)
```powershell
pwsh -File ./check.ps1
```

### Publish Portable Build & Verify Zero Bloat
```powershell
# Default: runs check.ps1 -> publishes framework-dependent win-x64 build + SnapLoom-v2.0.0-win-x64-fd.zip
pwsh -File ./publish.ps1

# Directory & bloat-gate verification only (skip zip and check.ps1)
pwsh -File ./publish.ps1 -NoZip -SkipChecks

# Self-contained portable archive (bundles .NET 8 runtime)
pwsh -File ./publish.ps1 -SelfContained
```

> `publish.ps1` enforces a strict release bloat & isolation gate: **0 FFmpeg (`ffmpeg.exe` / `ffprobe.exe` / `avcodec*.dll` / `avformat*.dll` / `x264*.dll` / `openh264*.dll`), 0 `onnxruntime.dll`, 0 `.onnx`, 0 `.so`, 0 SQLite (`e_sqlite3.dll` / `Microsoft.Data.Sqlite.dll` / `SQLitePCLRaw*.dll`)**, zero `OcrWorker`/`SnapLoom.Mcp` assemblies leaked into the main app directory, shared root WinRT DLLs for `--recorder-worker` (no duplicate copies), and the isolated `mcp\` folder strictly **≤ 1.0 MB**.

---

## Local MCP Setup Guide (Claude Desktop / Cursor / Antigravity)

1. Open **Settings → Pipeline & MCP** and enable **Local MCP Bridge** (optionally enable **Allow AI interactive capture requests**; running in standard user mode is recommended so Windows integrity isolation does not block standard-privilege AI clients).
2. Pick your host preset (**Claude Desktop** / **Cursor** / **Antigravity**) and click **Copy Config JSON** for your machine's exact path (example below):

```json
{
  "mcpServers": {
    "snaploom": {
      "command": "C:\\Tools\\SnapLoom\\mcp\\SnapLoom.Mcp.exe",
      "args": []
    }
  }
}
```

- **Claude Desktop**: Merge into `mcpServers` in `%APPDATA%\Claude\claude_desktop_config.json`.
- **Cursor**: Merge into `%USERPROFILE%\.cursor\mcp.json` (or project `.cursor\mcp.json`).
- **Antigravity**: Merge into `mcp_config.json` under `mcpServers` (keep only `command` and `args`, without a redundant `type` field).

---

## Community Offline OCR Packs (`pack.json` Zero-Code Plugins)

Once any official pack is installed (providing the shared runtime at `%LOCALAPPDATA%\ScreenshotApp\ocr-packs\runtime\`), you can add Korean, Russian, European, or custom PP-OCR ONNX models without writing code:

1. Open **Settings → Offline OCR Engine → Open Packs Directory** (`%LOCALAPPDATA%\ScreenshotApp\ocr-packs\packs\`).
2. Create a subdirectory (e.g. `packs\korean-v5\`) with your `det`/`rec` ONNX models, dictionary file, and `pack.json`.
3. Click **Refresh Pack List** to discover and activate it immediately:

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

> Security rules: `id` must match `[a-z0-9_-]{1,48}` and avoid reserved IDs (`v6-tiny`, `v5-mobile`, `runtime`); `preset` must be `"PPOCRv6Tiny"` or `"PPOCRv5"`; model file names must not contain path separators or `..`.

---

## License & Contributing

- **License**: Released under the **[GNU General Public License v3.0 (GPL-3.0)](LICENSE)**. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for open-source dependency and optional model notices.
- **Repository**: https://github.com/w15189410799-svg/SnapLoom
- **Issues**: https://github.com/w15189410799-svg/SnapLoom/issues
- **Contributing**: PRs and issues are welcome — please read [CONTRIBUTING.md](CONTRIBUTING.md) first.
