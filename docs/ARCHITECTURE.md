# ScreenshotApp 架构设计文档（ARCHITECTURE）

## 1. 技术栈选型
- **运行时与语言**：C# / `.NET 8 LTS`
- **桌面 UI 壳**：`WPF`（仅作为 Windows 薄展示层，配置 `PerMonitorV2` DPI 感知）
- **2D 渲染与图像引擎**：`SkiaSharp 2.88.9` + `SkiaSharp.Views.WPF 2.88.9`
- **Windows 底层互操作**：原生 Win32 API（`.NET 8 [LibraryImport]` P/Invoke 或 `Microsoft.Windows.CsWin32`）
- **单元测试**：`xUnit`

---

## 2. 分层架构与解耦红线

为保证 Windows 极致体验的同时预留未来跨平台演进空间，**纯业务逻辑与 Windows 底层/UI 必须严格物理分离**：

```text
ScreenshotApp.App.Windows (WPF 薄 UI 壳 / 托盘 / 覆盖层 / 队列胶囊 / 贴图窗)
    ├──> ScreenshotApp.Core (纯 net8.0 + SkiaSharp：队列、拼图、几何、交付格式化、配置)
    ├──> ScreenshotApp.Platform.Windows (纯 net8.0-windows：Win32 抓屏、多屏 DPI、剪贴板、热键、DWM)
    └──> ScreenshotApp.Platform.Abstractions (纯 net8.0 零依赖接口契约 + PixelRect)

依赖铁律：
- Core 仅依赖 Platform.Abstractions + SkiaSharp，严禁引用 Win32 / WPF / System.Drawing。
- Platform.Windows 仅依赖 Platform.Abstractions，不反向依赖 Core 或 WPF。
- 所有几何与屏幕坐标以物理像素 PixelRect (int) 为单一事实来源（Single Source of Truth）。
```

---

## 3. 前置探针（Spike）实测基线

| 探针 | 实测结论 |
| :--- | :--- |
| **Spike 1（剪贴板多图）** | 微信 PC 版、Codex 桌面端以及网页端均实测通过，使用 `CF_HDROP` 一次 `Ctrl+V` 粘贴多图正常。 |
| **Spike 2（高 DPI 覆盖层）** | 150% DPI 单屏 1:1 像素对齐正常，热唤起 `45~57ms`，退出截屏后 `LiveDIBs=0` 无泄漏。 |

---

## 4. 强制工程决策（源自 Spike 实测）

1. **剪贴板必须采用原生 Win32 `OpenClipboard` 避开死锁**
   - 严禁使用 WPF `System.Windows.Clipboard` 或 WinForms 封装的 `OleSetClipboard`（存在 OLE 剪贴板死锁与 STA 卡顿风险）。
   - `Platform.Windows` 必须直接调用 Win32 `OpenClipboard` / `EmptyClipboard` / `SetClipboardData` / `CloseClipboard`（配合短间隔重试退避应对其他进程瞬时占锁），写入 `CF_HDROP`、单图位图（`CF_DIB` / 注册 `"PNG"` 格式）与 `CF_UNICODETEXT`。
   - 多图落盘缓存目录（如 `%LOCALAPPDATA%\ScreenshotApp\cache\queue\`）需采用安全延迟清理（LRU 或下次启动清理），避免目标软件异步读取 `CF_HDROP` 文件时文件已被提前删除。

2. **150% DPI 少 1px 边界问题必须使用 `Math.BitIncrement` 修正**
   - 在 150% 等非整数缩放比下，物理像素转 WPF 逻辑尺寸（`physical / scale`）受 IEEE-754 浮点精度影响，可能被 WPF 向下取整导致覆盖窗或渲染画布少 `1px` 漏边。
   - 窗口逻辑边界及必要的缩放换算处必须使用 `Math.BitIncrement(...)` 进行精度修正，确保 1:1 物理像素严丝合缝。

3. **正式版锁定去掉 `BitBlt` 的 `CAPTUREBLT` 标志（默认仅 `SRCCOPY`）**
   - 静态冻结抓屏以 GDI `BitBlt` 为主方案（规避混合双显卡笔记本 DXGI 初始化黑屏风险）。
   - **Task 1 真机实测数据**（Windows 11 `10.0.26200`，`.NET 8.0.34`，`2560x1600 @ 150% DPI`，`WinSta0\Default`，预热 5 轮 + 40 轮交错采样，`tools/Benchmark-CaptureBlt.ps1`）：
     - `SRCCOPY | CAPTUREBLT`（`AlphaNorm=ON`）：`min=20.16ms` / `median=24.30ms` / `avg=24.18ms` / `p95=28.10ms` / `max=29.74ms`
     - `SRCCOPY`（`AlphaNorm=ON`）：`min=19.55ms` / `median=24.02ms` / `avg=23.70ms` / `p95=25.76ms` / `max=29.77ms`（中位 `-0.27ms / -1.1%`，P95 `-2.34ms`）
     - `SRCCOPY`（`AlphaNorm=OFF`）：`median=23.32ms`（SIMD Alpha 归一化开销仅 `+0.71ms`；本机 Win11 原始抓屏 4,096,000 像素 Alpha 全为 `255`，但保留默认 `NormalizeOpaqueAlpha=true` 以兜底异构显卡/驱动）
     - **分层透明窗捕获验证**：`SetLayeredWindowAttributes(LWA_ALPHA)` 与 `UpdateLayeredWindow(ULW_ALPHA)` 在 `WITH`/`WITHOUT CAPTUREBLT` 下均 100% 捕获且采样 BGR 逐像素一致（`W1=(223,2,222)`、`W2=(3,222,2)`）。
     - **资源释放**：140 轮全屏抓取退出后 `LiveDIBs=0`（`TotalAllocated=140, TotalDisposed=140`）。
   - **锁定结论**：默认 `GdiCaptureOptions.DefaultUseCaptureBlt = false`（仅 `SRCCOPY`，无透明窗损失、尾延迟更低且规避 GDI 光标闪烁），保留选项可配置。

4. **空闲 N 分钟自动销毁隐藏覆盖窗以压低常驻内存**
   - 采用“热预热 + 空闲回收”双态窗口生命周期：
     - **热态**：截屏退出后保留隐藏覆盖窗（释放抓屏位图 `LiveDIBs=0`），保障连续连拍保持 ~50ms 级热唤起。
     - **冷态回收**：当连续空闲 **N 分钟**（默认 `5` 分钟，可配置）无截图活动时，自动关闭并销毁隐藏覆盖窗，触发非托管渲染资源与托管内存释放，将日常静默常驻内存压至最低；下次热键触发时自动重建。

5. **物理双屏混合 DPI 登记为后续强制真机测试项**
   - Spike 2 仅在 150% 单屏环境验证通过。
   - 所有窗口枚举、抓屏与覆盖层代码必须从第一天按 **Per-Monitor 独立覆盖窗 + 支持负坐标的物理虚拟桌面矩形** 编写，禁止任何单屏/主屏 `(0,0)` 原点假设。
   - **后续真机必测清单（V1.0 发布门禁）**：
     - [ ] 物理双屏混合 DPI（如主屏 150% + 副屏 100%/200%）1:1 无模糊/无少 1px 验证
     - [ ] 副屏位于主屏左侧/上方（负物理坐标）时的热键定格、框选、窗口吸附与裁剪验证
     - [ ] 热插拔外接显示器或动态切换缩放比后，覆盖层拓扑自动刷新验证

---

## 5. V1.1 滚动长截图架构决策

1. **纯 `Core/Stitching` 零 Win32 依赖拼接引擎与速度档位模型**
   - 全部核心拼接算法（左右滚动条边距排除、吸顶 Header / 固定 Footer 静态带与局部微动桥接侦测、阶段一行投影粗搜 + 阶段二亚采样 RGB-SAD / 3 通道联合 NCC 精准验证、低纹理/回滚/触底/最大安全高度与总像素防 OOM 保护、增量条带存储与尾部缩略预览渲染）以及三档自动滚动速度预设映射（`Slow / Normal / Fast` 对应 `StepInterval` / `PostWheelWait` / `WheelDelta` 并持久化于 `AppConfig.Scrolling`）均归属纯 `net8.0` 的 `ScreenshotApp.Core`，严禁引入任何 Win32 / WPF / `System.Drawing` 依赖。

2. **外扩镂空穿透框 + `WDA_EXCLUDEFROMCAPTURE` 防抓帧污染**
   - 选区指示窗（`ScrollRegionFrameWindow`）向选区外侧扩张 ≥2~3px 物理像素绘制镂空边框（绝不侵入选区内部），设置 `WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` 实现 100% 鼠标事件穿透，不阻断目标窗口滚动。
   - 框窗与控制面板均启用 `SetWindowDisplayAffinity(..., WDA_EXCLUDEFROMCAPTURE)` 避免被 GDI `BitBlt` 截入；在不支持该 API 的旧版 Windows 上且控制条与选区重叠时，自动降级为抓帧前临时隐藏 + `DwmFlush()` + 无焦点恢复，并在副文案提示拖离选区。

3. **非激活控制与预览面板（不抢目标滚动窗焦点）**
   - `ScrollControlPanelWindow` 复用 `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` 与 `WM_MOUSEACTIVATE => MA_NOACTIVATE`，支持实时尾部预览、一键自动/手动切换、三档速度（`慢 / 标 / 快`）实时循环切换与落盘、低纹理/跳帧温和人话引导（无弹窗打断），以及入队 / 适配贴图 / 保存 / 复制 / 取消出口，全程绝不抢占目标窗口焦点。

4. **原生 `SendInput` 驱动、三类自动刹车与每帧 `LiveDIBs = 0` 保障**
   - 自动滚动由 `Platform.Windows` 原生 Win32 `SendInput`（`INPUT_MOUSE` + `MOUSEEVENTF_WHEEL`）向选区安全中心派发滚轮脉冲，并配合「移鼠超阈值（默认 12px）立即交还鼠标」「连续无变化触底暂停」「触及安全上限截断」三类自动刹车；手动模式支持用户随时滚轮、拖滚动条或 `PageDown` 翻页且停顿绝不误关会话。
   - 每帧 `ICapturedFrame` 拷贝进托管像素缓冲后必须在 `finally` 立即 `Dispose()`，配合进入长截图前无缝释放冻结覆盖层帧资源，确保滚动全程与会话退出/异常时 `LiveDIBs = 0`。

---

## 6. V1.2 离线 OCR 与智能脱敏架构决策

1. **纯契约与纯 Core 脱敏引擎严格零 WinRT / Win32 依赖**
   - `ScreenshotApp.Platform.Abstractions` 仅定义纯 `net8.0` 接口与不可变模型（`IOcrService`、`OcrImageInput`、`OcrResult`、`OcrLine`、`OcrWord`、`OcrAvailability`），严禁暴露任何 WinRT 类型。
   - `ScreenshotApp.Core/Ocr` 承载全部可跨平台复用的纯业务逻辑：OCR 文本清洗排版（剔除 CJK 字间多余空格）、高置信敏感信息正则/校验码/上下文检测引擎（“保键打值”与误报抑制）、行内跨 `OcrWord` 字符区间到 `PixelRect` 精确映射与矩形合并、以及 `AnnotationSessionState` 的单步批量原子撤销/重做（`AddBatch`）。
   - `Core` 与 `Platform.Abstractions` 的 `<TargetFramework>` 永远锁定纯 `net8.0`，继续受 `check.ps1` 硬门禁保护。

2. **Windows 原生 `Windows.Media.Ocr` 按需懒加载与坐标精准还原**
   - 仅 Windows 侧项目（`Platform.Windows`、`App.Windows` 及对应 Windows 测试项目）将 `<TargetFramework>` 升级为 `net8.0-windows10.0.19041.0`（`<SupportedOSPlatformVersion>10.0.17763.0</SupportedOSPlatformVersion>`），直接调用系统内置 `Windows.Media.Ocr.OcrEngine`，**零外部 AI 模型体积、零静默常驻内存、100% 本地离线**。
   - 语言选择优先尝试 `OcrEngine.TryCreateFromUserProfileLanguages()`，失败时自动回退 `OcrEngine.AvailableRecognizerLanguages`（优先 `zh-Hans*` / `en-*` / 首个可用语言）；无任何已安装语言包时返回明确降级状态，绝不抛未处理异常。
   - 针对小字号选区按需执行温和放大（如 1.5x~2x），针对超大图按 `OcrEngine.MaxImageDimension` 上限等比缩小，识别完毕后将每个 `OcrWord.BoundingRect` 精确反算回原始输入物理像素 `PixelRect`；所有 `SoftwareBitmap` 与缓冲必须确定性释放，全程保持 `LiveDIBs = 0`。

---

## 7. V1.3 双轨离线 OCR 与独立 `OcrWorker` 零常驻内存架构决策

1. **进程隔离红线（经隔离 OS 进程实测确认）**
   - 实测表明，在常驻托盘主进程内直接创建并 `Dispose()` `Microsoft.ML.OnnxRuntime.InferenceSession`（即便关闭 `EnableCpuMemArena` 与 `EnableMemoryPattern`）仍会永久滞留约 `+33.8 MB PrivateBytes`（调用 `SetProcessWorkingSetSize` 仅为 WorkingSet 换页假象，真实 `PrivateBytes` 纹丝不动）。
   - 因此高精度离线推理**严禁在主进程内加载 `onnxruntime.dll`**，必须由独立轻量 Framework-Dependent 子进程 `ScreenshotApp.OcrWorker.exe` 承载，配合 `EnableCpuMemArena = false`、`EnableMemoryPattern = false`、`DoAngle = false`、`Padding = 50 / ImgResize = 1024`（严禁对小截图使用 `PythonCompat 736` 避免峰值飙至 768 MB），实测 `PP-OCRv6 Tiny` 峰值仅 `50.1 MB`、热推 `87 ms`；内置**空闲自动退出看门狗（默认 45 秒）+ Win32 Job Object (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`)** 防孤儿进程，退出瞬间内核 100% 回收全部内存，主进程静默增量恒为 `0.00 MB`。

2. **双轨路由与按需动态原生库解析（零主包膨胀 + 100% 开源合规）**
   - `Platform.Windows` 提供 `OcrEngineRouter : IOcrService`，根据配置与本地离线包安装态路由至 `OutOfProcessOcrService`（`OcrWorker`）或兜底 `WinRtOcrService`，子进程异常/超时自动无缝降级至系统引擎。
   - 仅采用 Apache-2.0 / MIT / BSL-1.0 合法开源组件（`RapidOcrNet` + `PP-OCRv6 Tiny` + 按需提取的 `win-x64/onnxruntime.dll`，ZIP 约 `11.3 MiB`）；所有模型与 `onnxruntime.dll` 均由用户按需下载并强制 SHA-256 校验后存放于 `%LOCALAPPDATA%\ScreenshotApp\ocr-packs\`，`OcrWorker` 启动时通过 `NativeLibrary.SetDllImportResolver` 动态加载，主程序默认发布包不含任何模型与重型原生 DLL。
   - `WinRtOcrService` 预处理经 30 组实测收敛为：仅保留紧边截屏四周 `20px` 同底色 Padding 与小尺寸 Bilinear 放大（移除零收益暗色反色，严禁引入 Bicubic 振铃或 Otsu 二值化）。

---

## 8. 非托管资源与质量守门
- 所有 GDI 对象（`HDC`、`HBITMAP`、DIBSection）与 `SkiaSharp` 对象（`SKBitmap`、`SKImage`、`SKSurface`）必须由确定性 `IDisposable` 托管，并提供可验证的 `LiveDIBs` 调试计数，确保每次退出截图会话后回归 `0`。
- 一键质量检查脚本 `check.ps1` 作为所有分支合并的硬门禁：架构解耦检查 + `dotnet build` + `dotnet test` + `dotnet format --verify-no-changes`。
