using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Lifecycle;

/// <summary>
/// 全局热键配置项。
/// </summary>
public readonly record struct HotkeyBinding(HotkeyModifiers Modifiers, int VirtualKey, string DisplayName)
{
    public const int VirtualKeyF1 = 0x70;
    public const int VirtualKeyF3 = 0x72;
    public const int VirtualKeyA = 0x41;
    public const int VirtualKeyH = 0x48;
    public const int VirtualKeyPrintScreen = 0x2C;

    public static HotkeyBinding DefaultF1 => new(HotkeyModifiers.None, VirtualKeyF1, "F1");

    public static HotkeyBinding DefaultPinF3 => new(HotkeyModifiers.None, VirtualKeyF3, "F3");

    public static HotkeyBinding DefaultTogglePinVisibilityShiftF3 => new(HotkeyModifiers.Shift, VirtualKeyF3, "Shift+F3");

    public static HotkeyBinding DefaultDisablePinClickThroughAltF3 => new(HotkeyModifiers.Alt, VirtualKeyF3, "Alt+F3");

    public static HotkeyBinding AltA => new(HotkeyModifiers.Alt, VirtualKeyA, "Alt+A");

    public static HotkeyBinding CtrlShiftA => new(HotkeyModifiers.Control | HotkeyModifiers.Shift, VirtualKeyA, "Ctrl+Shift+A");

    public static HotkeyBinding CtrlShiftH => new(HotkeyModifiers.Control | HotkeyModifiers.Shift, VirtualKeyH, "Ctrl+Shift+H");

    public static HotkeyBinding PrintScreen => new(HotkeyModifiers.None, VirtualKeyPrintScreen, "PrintScreen");
}

/// <summary>
/// 覆盖层热预热与空闲回收配置。
/// </summary>
public sealed class OverlayLifecycleOptions
{
    public static readonly TimeSpan DefaultIdleDestroyTimeout = TimeSpan.FromMinutes(5);

    private TimeSpan _idleDestroyTimeout = DefaultIdleDestroyTimeout;

    public TimeSpan IdleDestroyTimeout
    {
        get => _idleDestroyTimeout;
        set
        {
            if (value <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Idle destroy timeout must be positive.");
            }

            _idleDestroyTimeout = value;
        }
    }
}

public enum OverlayPoolState
{
    Cold,
    Active,
    WarmHidden
}

public readonly record struct OverlaySessionActivation(bool NeedsRecreateWindows, bool TopologyChanged);

/// <summary>
/// 管理 Per-Monitor 覆盖窗双态生命周期（纯逻辑状态机，无 UI 依赖）：
/// - 热态 (WarmHidden)：截屏退出后保留隐藏覆盖窗以达成 ~50ms 级热唤起（但位图资源已释放、LiveDIBs=0）；
/// - 冷态 (Cold)：连续空闲 N 分钟（默认 5 分钟，基于单调时钟免疫墙钟回拨）或显示器拓扑变更后销毁覆盖窗以压低常驻内存。
/// </summary>
public sealed class OverlayPoolLifecycleController
{
    private readonly OverlayLifecycleOptions _options;
    private readonly TimeProvider _timeProvider;

    private IReadOnlyList<MonitorInfo> _cachedTopology = [];
    private long? _idleStartTimestamp;
    private bool _topologyDirty;

    public OverlayPoolLifecycleController(
        OverlayLifecycleOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        _options = options ?? new OverlayLifecycleOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public OverlayPoolState State { get; private set; } = OverlayPoolState.Cold;

    public OverlayLifecycleOptions Options => _options;

    public IReadOnlyList<MonitorInfo> CachedTopology => _cachedTopology;

    public OverlaySessionActivation BeginSession(IReadOnlyList<MonitorInfo> currentMonitors)
    {
        ArgumentNullException.ThrowIfNull(currentMonitors);

        if (currentMonitors.Count == 0)
        {
            throw new ArgumentException("At least one monitor is required to begin an overlay session.", nameof(currentMonitors));
        }

        bool topologyChanged = _topologyDirty || !AreTopologiesEqual(_cachedTopology, currentMonitors);
        bool needsRecreate = State == OverlayPoolState.Cold || topologyChanged;

        _cachedTopology = currentMonitors.ToArray();
        _topologyDirty = false;
        _idleStartTimestamp = null;
        State = OverlayPoolState.Active;

        return new OverlaySessionActivation(needsRecreate, topologyChanged);
    }

    /// <summary>
    /// 结束当前截屏会话，进入热隐藏态并记录单调时钟空闲起点。
    /// 调用方必须同时释放所有 ICapturedFrame 确保 LiveDIBs=0。
    /// </summary>
    public TimeSpan EndSession()
    {
        if (State == OverlayPoolState.Cold)
        {
            return TimeSpan.Zero;
        }

        State = OverlayPoolState.WarmHidden;
        _idleStartTimestamp = _timeProvider.GetTimestamp();
        return _options.IdleDestroyTimeout;
    }

    /// <summary>
    /// 返回当前距离空闲自动销毁的剩余时间；若不处于 WarmHidden 态则返回 null。
    /// 若已达到或超过超时阈值则返回 TimeSpan.Zero。
    /// </summary>
    public TimeSpan? GetRemainingIdleTime()
    {
        if (State != OverlayPoolState.WarmHidden || _idleStartTimestamp is null)
        {
            return null;
        }

        TimeSpan elapsed = _timeProvider.GetElapsedTime(_idleStartTimestamp.Value);
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        TimeSpan remaining = _options.IdleDestroyTimeout - elapsed;
        return remaining <= TimeSpan.Zero ? TimeSpan.Zero : remaining;
    }

    /// <summary>
    /// 检查当前是否满足空闲 N 分钟自动销毁条件（基于单调时间戳）。
    /// 若满足则切入 Cold 并返回 true；若尚未到期则返回 false 并输出精确剩余时间以便重新调度定时器。
    /// </summary>
    public bool TryDestroyIfIdle(out TimeSpan remaining)
    {
        TimeSpan? remainingNullable = GetRemainingIdleTime();
        if (remainingNullable is null)
        {
            remaining = TimeSpan.Zero;
            return false;
        }

        if (remainingNullable.Value > TimeSpan.Zero)
        {
            remaining = remainingNullable.Value;
            return false;
        }

        ForceDestroyToCold();
        remaining = TimeSpan.Zero;
        return true;
    }

    public bool TryDestroyIfIdle()
    {
        return TryDestroyIfIdle(out _);
    }

    /// <summary>
    /// 显示器热插拔或 DPI/分辨率变化通知。
    /// 若处于热隐藏态，立即转为冷态要求销毁过时覆盖窗；若处于活跃态，标记脏状态供下次唤起重建。
    /// </summary>
    public bool OnDisplayTopologyChanged()
    {
        _topologyDirty = true;

        if (State == OverlayPoolState.WarmHidden)
        {
            ForceDestroyToCold();
            return true;
        }

        return false;
    }

    /// <summary>
    /// 主动将覆盖窗回收至冷态（例如用户手动清理、修改空闲策略或程序退出）。
    /// </summary>
    public bool ForceDestroyToCold()
    {
        if (State == OverlayPoolState.Cold && _cachedTopology.Count == 0)
        {
            return false;
        }

        State = OverlayPoolState.Cold;
        _idleStartTimestamp = null;
        _cachedTopology = [];
        _topologyDirty = false;
        return true;
    }

    public static bool AreTopologiesEqual(IReadOnlyList<MonitorInfo> left, IReadOnlyList<MonitorInfo> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            if (left[i] != right[i])
            {
                return false;
            }
        }

        return true;
    }
}
