<h1>
  <img src="src/ScreenshotApp.App.Windows/Resources/SnapLoomLogo.png" alt="SnapLoom Logo" width="48" height="48" align="absmiddle" />
  SnapLoom
</h1>

简体中文 | [English](README_EN.md)

![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6?style=flat-square)
![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square)
![Version](https://img.shields.io/badge/Version-v2.3.0-00A8FF?style=flat-square)
![License](https://img.shields.io/badge/License-GPL--3.0-22C55E?style=flat-square)

**SnapLoom** 是一款面向 **Windows 平台、100% 本地离线、极速低内存** 的开源静动合一截屏与桌面视觉工作台（**V2.3.0**）。  
在全站零色偏中性炭黑现代 UI、全链路低延迟零卡顿响应与高 DPI 像素对齐手感之上，完整整合 **精准子区域智能吸附（零 NuGet 纯 COM `IUIAutomation2` 滚轮/`Tab` 切层）**、**专业自由字号/本机字体与四角等比缩放文字标注**、**截图浮窗工具栏分组自定义**、**零 FFmpeg 原生动态截屏与单路系统声音内录（MP4 音画同步 / GIF / 独立纯系统内录 M4A & WAV，明确不做麦克风）**、**多图连拍暂存队列（`CF_HDROP` 多图粘贴 / 智能拼图与美化出片 / 一键存至目录 / `@path`）**、**双模式稳健滚动长截图**、**双轨多语离线 OCR 与容错智能脱敏**、**活贴图轻量标记与贴边高清大图预览工作台**、**多格式独立质量导出与固定目录一键直存**、**自定义本地 CLI 管道与轻量本地 MCP 桥接**、**隐私优先零 SQLite 本地历史库与全画布灯箱**——全程无广告、无遥测、无强制登录，主发布包零 FFmpeg、零音频/UI 第三方库、零重型模型与 SQLite 膨胀。

---

## 核心特性（V2.3.0）

### 1. 极速基础截屏、高 DPI 精准对齐与分组矢量标注
- **毫秒级热唤起**：系统托盘静默常驻，支持自定义全局热键（默认 `F1`）触发全屏冻结；GDI `SRCCOPY` 全屏抓取中位 `< 30ms`、覆盖窗热唤起约 `11ms`。
- **高 DPI 1:1 像素对齐**：`PerMonitorV2` 独立覆盖窗 + `Math.BitIncrement` 逻辑边界修正，彻底消除 150% DPI 少 `1px` 漏边与模糊，全链路以物理像素 `PixelRect` 为单一事实来源。
- **DWM 窗口吸附 + 精准子区域智能吸附与放大镜取色**：按 Z-order 自动吸附顶层可见窗口（剔除透明阴影），空白桌面无多余干扰框；内置零 NuGet 纯 COM `IUIAutomation2`（`CUIAutomation8` + `200ms` 事务超时）会话级后台 MTA 非阻塞探测，自动穿透最大化应用与 Chromium/Electron 渲染层（跳过 `Intermediate D3D Window`），悬停时使用 **鼠标滚轮 / `Tab` / `Shift+Tab`** 在嵌套子面板、卡片、控件与整窗间丝滑切层，唤起 0 阻塞且退出归零（`LiveComObjects = 0`），设置页可一键开关；放大镜实时读取像素并支持 `HEX` / `RGB` 切换与一键复制。
- **图标化 10 大类标注 + 独立选择工具（`V`）**：
  - **选择工具（`V`）**：单选历史矢量标注二次编辑（移动、改色、切样式、修改步骤编号、调整放大镜半径与取样源、`Delete` 删除），严格保留原 Z-order；
  - **图形（`1`）**：矩形 / 圆角矩形 / 椭圆（描边 & 实心填充，`Shift` 锁正形）；
  - **线条（`2`）**：箭头 / 直线，支持拖拽单段与单点**连续多点折线 / 折线箭头**（`Shift` 锁 45°、`Backspace` 回退顶点）；
  - **画笔（`3`）· 记号笔（`4`）· 马赛克（`5`）· 橡皮擦（`7`）**：记号笔、马赛克与橡皮擦均支持自由涂抹 / 拉矩形框双模式；橡皮擦支持防穿透底图、局部擦损锁定与对象整擦三种语义；全流程操作级 `Ctrl+Z` / `Ctrl+Y` 撤销重做；
  - **文字标注专业升级（`6` · V2.2.0）**：告别 3 档圆点限制，提供 `10–144px` 自由字号（步进 / 常用字号网格 / 暗色连续滑块 / 滚轮与 `Ctrl+滚轮`）、按需异步读取本机已安装字体（零启动开销、本地化显示名与搜索过滤）以及选中文字框**四角正交投影等比拖拽缩放**，覆盖层与活贴图原地编辑（`E`）双端同步且跨会话记忆；
  - **步骤序号标号（`8`）· 聚光灯聚焦高亮（`9`）· 局部放大镜（`0`）**：序号支持单击自动递增圆圈与拖拽带尖尾指向气泡（撤销/删改实时同步编号）；聚光灯支持多亮区单层联合镂空压暗外围；局部放大镜支持 `1.5× / 2× / 3×` 放大、原地与错位切线引导双态合一，严格从已脱敏安全像素层采样，覆盖层与活贴图原地编辑双端一致。
- **截图浮窗工具栏分组自定义与极简炭黑统一（V2.2.0）**：浮窗「复制」换装双重叠线框矩形图标，去除连拍/复制彩色硬填充，收口为统一中性炭黑质感；设置中心「采拍与导出」内置可视化炭黑微缩预览条与拖拽/按钮编辑器，支持按**「标注工具（13 项）」**与**「输出与功能动作（11 项）」**两大分组自由开关显隐与组内排序（`Copy` 锁定必显可排序、自动消隐空分隔线、隐藏图标不禁用快捷键、热预热窗口即时生效）。

### 2. 多图连拍暂存队列（Staging Queue）
- **零打断连拍入队**：在选区按 `Space`、滚动长截图点「入队」或活贴图按 `Space` 即可落盘暂存并立即归还焦点，屏幕边缘自动浮现不抢焦点的**悬浮队列胶囊**（支持拖拽重排、单张删除与清空）。
- **4 种一键交付形态**：
  1. **多图复制（`CF_HDROP`）**：原生 Win32 `OpenClipboard` 一次粘贴全部 N 张独立原图至微信 PC、飞书、网页 AI 或桌面应用；
  2. **智能拼图与美化出片（Smart Collage）**：自动合成高清大图，支持 **纵向拼接 / 横向对比 / 2 列网格**、可选 `① ② ③` 步骤角标、一键套用美化外壳与「拼图并美化...」预览微调；
  3. **一键存至目录**：批量将队列全部截图按命名模板无覆盖直存固定目录（零历史回环）；
  4. **Coding Agent 路径交付**：一键复制绝对路径（**换行列表** 或 **`@path1 @path2`**），直接投喂给 CLI Agent / IDE 编程助手。

### 3. 双模式稳健滚动长截图（Scrolling Capture）
- **穿透高亮框与非激活面板**：选区态按 `L` 或点击长截图图标释放冻结帧，外扩镂空鼠标穿透框配合 `WDA_EXCLUDEFROMCAPTURE` 绝不挡操作也不污染画面；控制与尾部预览面板全程不抢目标窗口焦点。
- **自动滚轮 + 手动滚动双模式**：一键 `SendInput` 自动滚动并实时去重拼接；同时支持用户随时手动滚轮或拖动滚动条（适配虚拟列表、终端与远程桌面）。
- **三档速度与安全护栏**：支持 `慢 / 标 / 快` 三档速度实时切换并持久化；自动排除滚动条与吸顶/固定边，具备**移鼠刹车**、触底暂停、最大安全高度防 OOM 截断；完成后可直接入队、贴图、保存或复制。

### 4. 双轨多语离线 OCR 与零弹窗智能脱敏
- **双轨引擎 + 共享 `runtime\` 零重复下载**：
  - **系统内置保底（`Windows.Media.Ocr`）**：主发布包不含任何模型与 `onnxruntime.dll`，开箱零体积即可离线取字；
  - **独立子进程高精度离线 OCR（`OcrWorker`）**：全局在 `%LOCALAPPDATA%\ScreenshotApp\ocr-packs\runtime\` 仅存 1 份共享运行时（`onnxruntime.dll` 通过 HTTP `206 Range` 按需提取），官方内置 **`PP-OCRv6 Tiny`（中英极速，~6~13 MB）** 与 **`PP-OCRv5 Mobile`（中日英繁多语，~21~27 MB）**，并支持社区 `pack.json` 插件零代码热发现；支持通用 $N$ 列表格排版、视觉同行聚合与中文破折号 `——` 修复；子进程空闲 `45s` 自动退出（Win32 Job Object 防孤儿），主进程静默常驻 **`0.00 MB`** 增量。
- **5 层反误报本地智能脱敏（`M`）与零弹窗原地微调**：
  - 覆盖 API Key / 密钥与密码、邮箱、中国大陆手机号、非回环 IPv4、18 位身份证号及可选「账号与运维字段（严格模式）」，全量离线执行；
  - 悬停自动脱敏块显示分类微标签（绝不泄露原文），左键单击撤除单块（支持 `Ctrl+Z` 恢复）；按住 `Alt` 临时透视底层原文核对，但**导出烘焙铁律无视透视状态**，杜绝未打码泄密。

### 5. 活贴图与桌面视觉工作台（Live Pinboard Studio）
- **灵活悬浮操控**：支持 `F3` 原位/剪贴板贴图、`Ctrl+滚轮` 调透明度、`T` 鼠标穿透（内置全局 `Alt+F3` 安全逃逸）、双击折叠为迷你缩略胶囊、`R` 90° 旋转与 `H` 水平翻转。
- **轻量标记与同侧贴边高清大图预览**：
  - 按 `K` 键原地编辑**轻量标记**（6 色边框、序号 `1..99`、短书签），**零烘焙确保复制/导出原图纯净**，随工作台本地快照持久化；
  - 将多张贴图收纳至物理屏幕外缘（严防多屏接缝误吸），升级为半透明炭黑把手与 **`244×96` 大图卡片抽屉**，支持悬停/点击侧边高清放大预览（`Esc` 分层收起）并按需召回（隐私默认关闭自动恢复快照）。
- **贴图内原地二次编辑、一键美化出片、双图对比与像素测距**：
  - 按 `E` 进入**原地非破坏性二次矢量标注（含序号 `8` / 聚光灯 `9` / 局部放大镜 `0`）与智能脱敏**，随时回溯编辑；
  - 按 `B`（支持截屏选区、活贴图与历史画廊三端直达）呼出**一键克制美化出片预览窗**：内置 8 套精选渐变/纯色画布背景、4 档留白与圆角、柔和/深邃投影、自适应及 `16:9`/`4:3`/`1:1` 画幅与自动明暗三点装饰顶栏，基于最新含标注/脱敏合成图实时预览并一键复制 (`Ctrl+C`) / 入队 (`Space`) / 另存为 (`Ctrl+S`) / 快速保存 (`Ctrl+Shift+S`)，偏好持久化、关闭即释放零常驻内存；
  - 按 `D` 打开**双贴图对比窗**，支持 **卷帘对比 / 像素 Diff 热力图 / 叠透对比**；
  - 按 `M` 进入**贴图内像素测距与取色**模式，精准测量间距、尺寸与色值；按 `O` 一键离线提取贴图文字。

### 6. 自定义本地 CLI 后处理管道与轻量本地 MCP 桥接
- **自定义本地 CLI 后处理管道**：强制采用结构化 `Executable + ArgumentList` 直调（严禁 `cmd.exe /c` 拼接），结合 `ChildProcessJobObject` 进程树清理与并发限流；支持 `{file}`、`{files}`（独立数组展开）、`{dir}`、`{window}`、`{ocr}`、`{ocr_file}`、`{meta_file}` 安全占位符与 **BatBadBut（CVE-2024-24576）硬拦截**；未启用任何动作时三入口零视觉噪音，设置中心内置预设模板与沙盒「测试运行」（绝不覆写剪贴板与连拍队列）。
- **轻量本地 MCP 桥接（Model Context Protocol）**：独立纯 `net8.0` 极轻 `mcp\SnapLoom.Mcp.exe`（0 NuGet、不依赖 SkiaSharp/WPF/历史库，`mcp\` 目录严格 ≤ 1 MB），通过仅同用户 SID 可连的本地命名管道与主程序通信；**双层开关默认全关闭（静默 `0.00 MB` 增量）**，绝不偷读未入队截图、系统剪贴板或本地截屏历史库，仅提供 3 个高价值原子工具：
  1. `list_staged_captures`：列出连拍队列纯文本元数据（零图防爆上下文）；
  2. `get_capture_context`：按需获取单张降采样图像（长边 ≤ `1568px`、≤ `512 KB`）与离线 OCR 文本；
  3. `request_user_capture`：默认关闭；开启后每次均弹出非抢焦点确认胶囊，手动框选才交付，内置冷却、连续拒接 5 分钟熔断静默与最近 20 条纯内存审计。

### 7. 隐私优先的轻量本地截屏历史库
- **零 SQLite / `0.39ms` 多词秒搜**：独立本地目录 `%LOCALAPPDATA%\ScreenshotApp\history\`，采用单文件原子替换 `index.json`（含 `.bak` 自动回退）+ 无损 PNG 原图 + 后台预生成 `320px` JPEG 缩略图与 `10 分钟` SHA-256 防重；默认上限 `100 条 / 150 MB` 双上限 LRU 淘汰（收藏项严格保护），无任何 SQLite 原生/托管库依赖，退出时有界 `1.5s` 幂等落盘且日常静默 `0.00 MB` 增量。
- **五重隐私护栏与透明边界**：
  - **脱敏不留裸图**：贴图入库前必烘焙矢量标注与马赛克，二次脱敏导出原地轮换覆写历史并清空旧 OCR；智能脱敏对未打码底图跑出的 OCR 原文**严禁写入搜索索引**；
  - **与 MCP 严格隔离**：MCP 桥接零历史接口、零物理目录耦合，AI 客户端绝不可检索用户本地历史；
  - **敏感窗口自动跳过**：无需管理员权限自动识别并跳过 KeePass / 1Password / Bitwarden 等密码管理器、系统凭据窗及 Edge / Firefox 无痕窗；同时坦诚提示 **Chrome / Brave 打开具体网页后系统不暴露无痕状态**，访问敏感网页可随时通过托盘「暂停历史记录（15 分钟）」或设置页自定义排除进程。
- **全键盘深色历史画廊与零占锁灯箱**：单例懒创建、关窗 6 步零残留销毁；中性炭黑视觉焕新与副标题去重，打开即聚焦多词搜索框与筛选芯片（`全部 / 收藏 / 已脱敏 / 有文字`），支持单击预览图或按 `Z` 进入**窗口内零占锁全画布灯箱**（`25%~500%` 滚轮缩放 / 拖拽平移 / `Esc` 分层退出），以及全键盘一键复现：复制 (`Enter`/`Ctrl+C`)、复制路径 (`Ctrl+Shift+C`)、另存 (`Ctrl+S`) / 快存 (`Ctrl+Shift+S`)、贴图 (`F3`)、入队 (`Space`)、美化出片 (`B`)、按需补做离线 OCR (`O`)、自定义 CLI 动作、收藏锁定 (`P`)、定位文件与就地内联确认一键焚毁（所有复现均跳过历史回环）。

### 8. 多格式独立质量导出、安全命名模板与固定目录直存
- **多格式无膨胀编码与独立质量记忆**：纯 Core SkiaSharp 统一支持 **PNG（无损默认，设置页自动隐藏质量滑块）/ JPEG（`50%~100%`）/ 有损 WebP（`50%~95%` 安全上限，瞬时编码零卡顿）**，JPEG 与 WebP 质量参数独立记忆；另存为弹窗严格以最终路径扩展名为准，且非 PNG 导出绝不污染本地历史库的无损 PNG 原图。
- **安全文件名模板与防覆盖落盘**：支持 `{yyyy}`、`{MM}`、`{dd}`、`{HH}`、`{mm}`、`{ss}`、`{yyyyMMdd}`、`{HHmmss}`、`{window}`、`{w}`、`{h}` 占位符与设置页实时预览；自动清洗非法字符、折叠空 `{window}` 连接符、剥离路径穿越并拦截 Windows 保留设备名，重名通过原子 `CreateNew` 自动 `_1 / _2` 递增绝不覆写旧文件。
- **固定目录直存与全链路静默快存**：选区工具条直观提供「快速保存」按钮，并支持在设置页开启 **「`Ctrl+S`/保存默认直存固定目录」**（连拍队列亦支持一键「存至目录」批量无覆盖落盘）；截屏选区、活贴图、美化预览窗、双图对比窗与历史画廊均支持 `Ctrl+Shift+S` 免弹窗直接落盘并轻提示，非抢焦点滚动长截图控制条支持 `Shift + 点击保存` 快速落盘；同时提供可选「复制截图时自动静默保存」（默认关闭，历史画廊复现与纯文本复制不误触发）。

### 9. 零 FFmpeg 原生动态截屏与单路系统声音内录（MP4 / GIF / M4A / WAV · V2.3.0）
- **一键选区录屏、隐身界面与主按钮左置固定锚位**：选区态按 `R` 或点击录屏图标即启动区域录屏（支持单显 1:1 物理像素裁剪、偶数对齐与 Win11 静默抑黄框）；镂空穿透高亮框与 `WS_EX_NOACTIVATE` 悬浮控制条均施加 `WDA_EXCLUDEFROMCAPTURE`，画面零穿帮且不抢焦点，支持就绪态快速切换 `MP4 / GIF` 与光标开关；**`● 开始录制` 与 `■ 停止录制` 锁定在最左侧同一固定槽位与同宽，`Ready → Recording → Encoding` 切换原地锚定左边缘（仅极窄越界时最小夹紧），无需移动鼠标即可启停**。
- **MP4 区域录屏系统内录（V2.3.0 · 零 FFmpeg / 零 NAudio）**：预备态点击 MP4 专属小喇叭一键开关系统声（与设置页双向持久化记忆），采用纯 COM vtable **WASAPI Loopback** 采集单路电脑系统声音（QPC 静音补帧 0 幽灵音量条、WGC 首帧 pre-roll 排空、播放设备热插拔静音保底自动重连）+ 原生 **Media Foundation AAC** 双流音画同步与双轨 `moov` FastStart 秒播封装；同时内置 16 位定点 **BT.709** 色彩转换、硬编转软编自动降级与 Windows N/KN 缺 Media Feature Pack 友好中文提示（一键改录 GIF）。
- **独立纯系统内录悬浮胶囊（M4A / WAV · V2.3.0）**：通过托盘菜单「录制系统声音」或可选全局一键启停热键唤起炭黑极简隐身胶囊（不污染截图选区浮窗），同样严守**主按钮左置锚定零位移**并内置 **20Hz 零 GC 实时电平可视化**；支持默认 `.m4a`（AAC）与无损 `.wav`（Windows N/KN 缺媒体功能包也可一键改用 WAV 零依赖录制），完成后自动复用交付胶囊（拖放文件 / 复制文件 / 复制路径 / 打开位置 / 兼容 CLI 管道）。
- **纯托管流式两遍法 GIF**：录制期增量累加 33³ Wu 直方图，停录后算 255+1 调色板 + 色差阈值自适应 Bayer 4×4 抖动 + AVX2 SIMD 脏矩形 + 零分配哈希 LZW，静态画面零雪花且峰值内存可控。
- **短生命周期 `--recorder-worker` 子进程隔离与隐私音频边界**：复用主程序同目录 WinRT DLL 零重复膨胀，由 `ChildProcessJobObject` 防孤儿守护；录完即退出由 OS 内核 100% 回收显卡与音频句柄，常驻进程维持 **`0.00 MB`** 增量与 `MediaResourceTracker == 0`。**明确不做麦克风录音**（绝不弹出麦克风权限请求、绝不触发蓝牙耳机 HFP 通话模式劣化 A2DP 音质）。
- **纯 `CF_HDROP` 交付与历史库隔离**：区域录屏与独立内录落盘后均仅写入纯文件列表（绝不混写 `CF_DIB`/PNG），可直接 `Ctrl+V` 粘贴至微信、飞书、GitHub 或 Discord，并与本地静图历史库物理隔离不占用历史配额。

### 10. 中性炭黑现代 UI、全链路低延迟响应与极简低内存架构（V2.2.0）
- **品牌视觉与中性炭黑无边框一体化设计**：多分辨率裁剪 `S` 品牌图标覆盖 EXE、任务栏、全窗与托盘；全站统一零色偏中性炭黑色板（侧栏 0px 贯通无边框设置窗、全局 `8px` 无箭头暗色滚动条、现代暗色滑块与统一炭黑截图浮窗），并同步至历史画廊、美化预览、连拍队列与录屏胶囊。
- **全链路低延迟响应与零卡顿设置中心（V2.2.0）**：严守静默常驻 **`0.00 MB`** 增量底线，实现 Media Foundation 异步探测串行缓存、托盘非截屏项零 `DwmFlush` 直达、贴图快照/OCR 发现缓存与历史异步加载、设置中心脏页签定向刷新及按 `Dispatcher` 懒加载共享只读样式字典，彻底消除首次点进设置页签的微顿。
- **按需懒创建 Win11 深色托盘菜单 & 7 页签原生设置中心**：托盘右键采用零第三方依赖、按需懒创建的极致瘦身 Win11 深色带图标/快捷键/级联子菜单浮窗（静默 0 实例、`0.00 MB` 增量）；设置中心严格保持 7 大页签——「常规与热键」「**采拍与导出**（浮窗工具栏分组显隐与排序可视化编辑器、智能子区域吸附开关、连拍拼图与美化、滚动速度、PNG/JPEG/WebP 独立质量、固定目录默认直存与区域录屏全套参数）」「活贴图工作台」「隐私与历史」「离线 OCR 引擎」「管道与 MCP」「关于与开源」，关窗即彻底销毁。
- **低内存与权限平滑交接**：退出会话立即释放全部原生资源（`LiveDIBs = 0`、`Win32UiaInterop.LiveComObjects = 0`、`MediaResourceTracker == 0`），空闲自动回收覆盖窗；支持托盘一键双向提权 ↔ 降权热键无缝交接与当前用户级开机自启。

---

## 快捷键速查

| 场景 | 快捷键 / 操作 | 说明 |
| :--- | :--- | :--- |
| **全局常驻** | `F1`（设置中心可自定义） / `F3` | 唤起截屏覆盖层 / 将剪贴板图像贴图到桌面 |
| **全局常驻** | `Shift+F3` / `Alt+F3` | 一键隐藏或显示全部贴图 / 安全解除全部贴图鼠标穿透 |
| **全局常驻** | 单击 / 右键托盘图标 | 单击立即截屏；右键直达历史记录、暂停 15 分钟/清空历史、贴图工作台、离线 OCR 引擎、设置中心、提权 ↔ 降权与退出 |
| **全局历史（可选）** | 未绑定（可在设置中心绑定如 `Ctrl+Shift+H`） | 桌面随时一键唤出本地截屏历史快搜窗口（默认未绑定，零抢键风险） |
| **截屏选区** | 悬停单击 / `滚轮` & `Tab` & `Shift+Tab` / 拖拽 / `↑↓←→`（`Ctrl` ×10） | DWM 窗口吸附 / 子区域智能吸附切层 / 自由框选 / `1px` 与 `10px` 精准微调 |
| **截屏取色** | `C` / `Shift`（选区前） | 复制像素色值并退出 / 切换 `HEX` 与 `RGB` |
| **截屏交付** | 双击 / `Enter` / `Ctrl+C` / `Space` / `Ctrl+S` / `Ctrl+Shift+S` / `B` / `F3` | 复制单图 / 入队 / 另存图像 / 静默快速保存 / 直达美化出片 / 原位贴图 |
| **智能脱敏 & OCR** | `M` / `O`（选区态） | `M` 一键本地智能脱敏打码；`O` 极速离线提取文字写入剪贴板 |
| **脱敏微调** | 悬停单击自动脱敏块 / 按住 `Alt` | 单击撤除单块脱敏（`Ctrl+Z` 原位恢复）；按住 `Alt` 临时透视底层原文（导出仍 100% 完整打码） |
| **滚动长截图** | `L`（选区态） | 进入滚动长截图：自动/手动双模式、`慢/标/快` 速度切换、移鼠刹车，支持入队/贴图/另存（`Shift+点击` 快存）/复制 |
| **区域录屏** | `R`（选区态） | 一键启动零 FFmpeg 原生区域录屏（MP4/GIF），悬浮控制条切换格式、光标与 MP4 系统声内录，落盘纯 `CF_HDROP` 并弹出可拖拽完成胶囊 |
| **独立系统内录** | 托盘「录制系统声音」 / 可选全局热键 | 唤起炭黑极简悬浮内录胶囊（默认未绑键零抢键；绑键后一键唤起 / 开始 / 停止保存 M4A 或无损 WAV，20Hz 实时电平，不访问麦克风） |
| **标注工具** | `V` · `1`~`9` · `0` | `V` 选择编辑 · `1` 图形 · `2` 线条/折线 · `3` 画笔 · `4` 记号笔 · `5` 马赛克 · `6` 文字 · `7` 橡皮擦 · `8` 步骤序号 · `9` 聚光灯 · `0` 局部放大镜（隐藏浮窗图标不禁用快捷键） |
| **文字标注** | `滚轮` / `Ctrl+滚轮` / 选中框四角拖拽 | 自由调节 `10–144px` 字号 / 选中文字框四角正交投影等比缩放（支持搜索切换本机已安装字体，覆盖层与活贴图 `E` 双端同步） |
| **标注辅助** | `Shift` / `Backspace` / `Delete` / `Ctrl+Z` & `Ctrl+Y` | 正形与 45° 锁角 / 折线回退顶点 / 删除选中标注 / 撤销重做 |
| **截屏取消** | 右键 / `Esc` | 右键逐层回退（编辑→标注→选区→吸附→退出）；`Esc` 直接退出 |
| **活贴图操作** | 拖拽 / 滚轮 / `Ctrl+滚轮` / `Ctrl+0` / 双击 | 移动 / 缩放 / 调节透明度 / 恢复 100% / 折叠或展开缩略胶囊 |
| **活贴图进阶** | `K` / `T` / `R` / `H` / `E` / `B` / `M` / `D` / `O` / `Space` | 编辑标记与书签 / 鼠标穿透 / 旋转 90° / 水平翻转 / 原地二次标注与脱敏 / 一键美化出片 / 像素测距取色 / 双图对比 / 提取文字 / 入队 |
| **活贴图交付** | `Ctrl+C` / `Ctrl+S` / `Ctrl+Shift+S` / 中键 & `Esc` & `×` | 复制贴图 / 另存图像 / 静默快速保存 / 关闭贴图 |
| **历史快搜浮窗** | `单击预览图` & `Z` / `Ctrl+Shift+C` / `Enter` & `Ctrl+C` / `Ctrl+S` / `Ctrl+Shift+S` / `F3` / `Space` / `B` / `O` / `P` / `Delete` / `Esc` | 灯箱放大缩放 / 复制文件路径 / 复制原图 / 另存 / 静默快存 / 贴图 / 入队 / 美化出片 / 按需 OCR / 收藏锁定 / 删除单条 / 退灯箱、清空搜索或关窗 |

---

## 架构分层

```text
src/
├── ScreenshotApp.Platform.Abstractions   # 纯 net8.0 零 Windows 依赖接口契约（IOcrService / ISubRegionDetector / Recording IPC / PixelRect）
├── ScreenshotApp.Core                    # 纯 net8.0 + SkiaSharp：选区与子区域切层、矢量标注、智能脱敏与 N 列表格排版、滚动拼接、连拍拼图、BT.709 NV12 / 两遍法 GIF / 重采样与流式 WAV / 双轨 MP4·M4A FastStart 录屏内核、活贴图轻量标记与设置快照
├── ScreenshotApp.Platform.Windows        # net8.0-windows10.0.19041.0：GDI 抓屏、WGC 区域录屏、纯 COM vtable WASAPI Loopback 与 MediaFoundation H.264/AAC 编码、零 NuGet COM IUIAutomation2 非阻塞子区域探测（Win32UiaInterop）、双轨 OCR 路由与 206 Range 离线包、DWM 吸附、OpenClipboard、SendInput、热键与托盘
├── ScreenshotApp.OcrWorker               # 纯 net8.0 独立高精度 OCR 子进程（隔离发布于 ocr-worker\，复用共享 runtime\，空闲 45s 自动退出）
├── ScreenshotApp.Mcp                     # 纯 net8.0 零 NuGet 极轻 MCP stdio 桥接（隔离发布于 mcp\SnapLoom.Mcp.exe，总增量 ≤ 1 MB）
└── ScreenshotApp.App.Windows             # 零第三方 UI 依赖纯原生中性炭黑 WPF 壳（含无 WPF 短生命周期 --recorder-worker 录屏入口）：PerMonitorV2 覆盖窗、原生暗色托盘菜单、滚动/录屏穿透框与隐身控制条、悬浮队列、活贴图与贴边大图预览、历史灯箱与 7 页签无边框设置中心
tests/
├── ScreenshotApp.Core.Tests              # 纯 Core 算法与状态机单测
├── ScreenshotApp.Platform.Windows.Tests  # Windows 平台适配与 OCR 包原子管理单测
└── ScreenshotApp.App.Windows.Tests       # WPF STA 交互、活贴图工作台与设置中心单测
```

---

## 构建、验收与便携打包

### 环境要求
- Windows 10 / 11（`x64` 或 `ARM64`）
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（`8.0.400+`）
- PowerShell 7（`pwsh`）

### 本地开发运行
```powershell
dotnet run --project src/ScreenshotApp.App.Windows/ScreenshotApp.App.Windows.csproj
```

### 一键质量门禁（架构隔离守卫 + 0 警告构建 + 全量单测 + 格式检查）
```powershell
pwsh -File ./check.ps1
```

### 便携版发布与零膨胀校验
```powershell
# 默认：运行 check.ps1 -> 发布 win-x64 轻量框架依赖版并输出 SnapLoom-v2.3.0-win-x64-fd.zip
pwsh -File ./publish.ps1

# 仅验证目录与零膨胀门禁（不打包 zip、跳过重复 check）
pwsh -File ./publish.ps1 -NoZip -SkipChecks

# 独立自包含便携版（内含 .NET 8 运行时，目标机免装桌面运行时）
pwsh -File ./publish.ps1 -SelfContained
```

> `publish.ps1` 内置发版硬门禁：自动校验发布包中 **0 FFmpeg（`ffmpeg.exe` / `ffprobe.exe` / `avcodec*.dll` / `avformat*.dll` / `x264*.dll` / `openh264*.dll`）、0 `onnxruntime.dll`、0 `.onnx`、0 `.so`、0 SQLite（`e_sqlite3.dll` / `Microsoft.Data.Sqlite.dll` / `SQLitePCLRaw*.dll`）**，`OcrWorker` / `SnapLoom.Mcp` 依赖严禁泄漏至主程序根目录，`--recorder-worker` 共享主目录零重复 WinRT 副本，且独立 `mcp\` 目录严格 **≤ 1.0 MB**。

---

## 本地 MCP 客户端接入指南（Claude Desktop / Cursor / Antigravity）

1. 在 **设置中心 → 管道与 MCP** 中打开 **「启用本地 MCP 桥接」**（如需 AI 请求互动截屏，可再按需开启第二层开关；建议以普通用户模式运行以避免 Windows 完整性级别拦截）。
2. 选择宿主预设（**Claude Desktop** / **Cursor** / **Antigravity**），点击 **「一键复制配置」** 获取含本机真实绝对路径的 JSON（也可手动参考下例）：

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

- **Claude Desktop**：合并进 `%APPDATA%\Claude\claude_desktop_config.json` 的 `mcpServers`。
- **Cursor**：合并进 `%USERPROFILE%\.cursor\mcp.json`（或项目级 `.cursor\mcp.json`）。
- **Antigravity**：合并进 MCP 配置文件 `mcp_config.json`（保持仅含 `command` 与 `args`，无需冗余 `type` 字段）。

---

## 社区自定义 OCR 语言包（`pack.json` 零代码扩展）

安装任意官方高精度包获得共享运行时（`%LOCALAPPDATA%\ScreenshotApp\ocr-packs\runtime\`）后，可在 **设置中心 → 离线 OCR 引擎 → 打开语言包目录**（默认 `%LOCALAPPDATA%\ScreenshotApp\ocr-packs\packs\`）新建子目录，放入 `det` / `rec` ONNX 模型、词典文件与 `pack.json`，点击「刷新语言包列表」即可自动热发现并一键启用：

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

> 安全约束：`id` 仅允许 `[a-z0-9_-]{1,48}` 且不可与官方保留 ID（`v6-tiny` / `v5-mobile` / `runtime`）冲突；`preset` 仅接受 `"PPOCRv6Tiny"` 或 `"PPOCRv5"`；模型文件名禁止包含路径分隔符或 `..`。

---

## 开源协议与参与贡献

- **开源协议**：本项目采用 **[GNU General Public License v3.0 (GPL-3.0)](LICENSE)** 协议开源，第三方开源依赖及可选模型声明详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
- **代码仓库**：https://github.com/w15189410799-svg/SnapLoom
- **问题反馈**：https://github.com/w15189410799-svg/SnapLoom/issues
- **贡献指南**：欢迎提交 Issue 与 Pull Request，参与前请阅读 [CONTRIBUTING.md](CONTRIBUTING.md)。
