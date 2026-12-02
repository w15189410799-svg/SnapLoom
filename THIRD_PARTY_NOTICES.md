# Third-Party Open Source Notices / 第三方开源组件声明

SnapLoom is licensed under the **GNU General Public License v3.0 (GPL-3.0)** (see [LICENSE](LICENSE)).  
This project builds upon the following open-source libraries, tools, and optional external models. All bundled dependencies use GPL-3.0-compatible permissive licenses.

> **零闭源组件与零内置模型声明 / Zero Closed-Source & Zero Bundled Model Statement**  
> SnapLoom 主发布包（含便携版压缩包）**不包含任何闭源 DLL、商业 SDK 或预置神经网络大模型权重**。高精度离线 OCR 所需的 `onnxruntime.dll` 与 `PaddleOCR` 模型权重均在用户主动操作时按需外置下载至 `%LOCALAPPDATA%\ScreenshotApp\ocr-packs\`，并执行全量 SHA-256 校验。

---

## 1. Runtime & Application Dependencies（主程序与独立子进程依赖）

| Component | Version | License | Usage & Notes | Source |
| :--- | :--- | :--- | :--- | :--- |
| **.NET 8 Runtime / SDK & WPF** | `8.0.x` | MIT | Windows 桌面应用运行时与纯原生 WPF 界面壳层 | https://github.com/dotnet/runtime |
| **SkiaSharp** & **SkiaSharp.Views.WPF** | `2.88.9` | MIT (underlying Google Skia: BSD-3-Clause) | 高性能 2D 矢量标注渲染、拼图合成、马赛克/脱敏与图像编码导出 | https://github.com/mono/SkiaSharp |
| **Microsoft.ML.OnnxRuntime.Managed** | `1.29.0` | MIT | 仅隔离引用在独立子进程 `ScreenshotApp.OcrWorker` 中的托管绑定（主发布包严禁打包 `onnxruntime.dll`） | https://github.com/microsoft/onnxruntime |
| **RapidOcrNet** | `4.2.0` | Apache-2.0 | 仅隔离引用在 `ScreenshotApp.OcrWorker` 中的离线文字检测/方向分类/识别封装 | https://github.com/RapidAI/RapidOCR |

---

## 2. Optional On-Demand External Components（按需外置下载组件，未随主包分发）

The following files are **not** included in this repository or in SnapLoom release archives. They are fetched on demand only when the user explicitly initiates an offline OCR pack download from the Settings Center or tray menu:

| Component | License | Delivery & Verification | Source |
| :--- | :--- | :--- | :--- |
| **Microsoft.ML.OnnxRuntime (`onnxruntime.dll`, `1.29.0`, `win-x64`)** | MIT | 通过 HTTP `206 Range` 从官方 NuGet 源按需提取至共享 `runtime\` 目录，执行精确字节长度与 SHA-256 校验 | https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime |
| **PaddleOCR Models (`PP-OCRv6 Tiny` / `PP-OCRv5 Mobile` / `PP-LCNet` textline orientation classifier)** | Apache-2.0 | 通过 RapidOCR 公开仓库按需下载至 `packs\<packId>\` 与 `runtime\`，执行精确字节长度与 SHA-256 校验 | https://github.com/PaddlePaddle/PaddleOCR |

---

## 3. Development & Test Dependencies（开发与测试依赖，不随发布包分发）

| Component | Version | License | Usage | Source |
| :--- | :--- | :--- | :--- | :--- |
| **xUnit** | `2.9.2` | Apache-2.0 | 单元与集成测试框架 | https://github.com/xunit/xunit |
| **xunit.runner.visualstudio** | `2.8.2` | Apache-2.0 | Visual Studio / `dotnet test` 测试适配器 | https://github.com/xunit/visualstudio.xunit |
| **Microsoft.NET.Test.Sdk** | `17.11.1` | MIT | .NET 测试托管平台 | https://github.com/microsoft/vstest |

---

## 4. License Compatibility Note

- **MIT** and **BSD-3-Clause** licenses are permissive and compatible with **GNU GPL-3.0**.
- **Apache License 2.0** is explicitly compatible with **GNU GPL-3.0** as recognized by the Free Software Foundation (FSF).
- Copyright notices and license terms of all third-party components remain the property of their respective authors.
