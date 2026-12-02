using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Lifecycle;

public sealed class OverlayPoolLifecycleControllerTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1540),
        144,
        144,
        IsPrimary: true);

    private static readonly MonitorInfo Secondary100 = new(
        @"\\.\DISPLAY2",
        new PixelRect(-1920, 0, 1920, 1080),
        new PixelRect(-1920, 0, 1920, 1040),
        96,
        96,
        IsPrimary: false);

    [Fact]
    public void WarmReuse_SameTopologyWithinIdleTimeout_ReusesExistingWindows()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
        OverlayLifecycleOptions options = new() { IdleDestroyTimeout = TimeSpan.FromMinutes(5) };
        OverlayPoolLifecycleController controller = new(options, clock);

        OverlaySessionActivation first = controller.BeginSession([Primary150]);
        Assert.True(first.NeedsRecreateWindows);
        Assert.Equal(OverlayPoolState.Active, controller.State);

        TimeSpan timeout = controller.EndSession();
        Assert.Equal(TimeSpan.FromMinutes(5), timeout);
        Assert.Equal(OverlayPoolState.WarmHidden, controller.State);

        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.False(controller.TryDestroyIfIdle(out TimeSpan remaining));
        Assert.Equal(TimeSpan.FromMinutes(1), remaining);
        Assert.Equal(OverlayPoolState.WarmHidden, controller.State);

        OverlaySessionActivation second = controller.BeginSession([Primary150]);
        Assert.False(second.NeedsRecreateWindows);
        Assert.False(second.TopologyChanged);
        Assert.Equal(OverlayPoolState.Active, controller.State);
    }

    [Fact]
    public void IdleTimeoutElapsed_DestroysWarmPoolToCold_AndReportsExactRemainingWhenEarly()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
        OverlayLifecycleOptions options = new() { IdleDestroyTimeout = TimeSpan.FromMinutes(5) };
        OverlayPoolLifecycleController controller = new(options, clock);

        _ = controller.BeginSession([Primary150]);
        _ = controller.EndSession();

        // 提前 1ms 检查（模拟 DispatcherTimer 粒度早到）：不应销毁，但必须返回精确剩余时间 1ms
        clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromMilliseconds(1));
        Assert.False(controller.TryDestroyIfIdle(out TimeSpan remaining));
        Assert.Equal(TimeSpan.FromMilliseconds(1), remaining);
        Assert.Equal(OverlayPoolState.WarmHidden, controller.State);

        // 补足 1ms 后立即销毁至冷态
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(controller.TryDestroyIfIdle(out TimeSpan remainingAfter));
        Assert.Equal(TimeSpan.Zero, remainingAfter);
        Assert.Equal(OverlayPoolState.Cold, controller.State);
        Assert.Empty(controller.CachedTopology);

        OverlaySessionActivation next = controller.BeginSession([Primary150]);
        Assert.True(next.NeedsRecreateWindows);
        Assert.Equal(OverlayPoolState.Active, controller.State);
    }

    [Fact]
    public void IdleTimeout_UsesMonotonicTimestamp_UnaffectedByWallClockRollback()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
        OverlayLifecycleOptions options = new() { IdleDestroyTimeout = TimeSpan.FromMinutes(5) };
        OverlayPoolLifecycleController controller = new(options, clock);

        _ = controller.BeginSession([Primary150]);
        _ = controller.EndSession();

        // 模拟 NTP 将系统墙钟向回拨 30 分钟，但单调时钟实际推进了 5 分钟
        clock.ShiftWallClock(TimeSpan.FromMinutes(-30));
        clock.AdvanceMonotonicOnly(TimeSpan.FromMinutes(5));

        Assert.Equal(TimeSpan.Zero, controller.GetRemainingIdleTime());
        Assert.True(controller.TryDestroyIfIdle(out TimeSpan remaining));
        Assert.Equal(TimeSpan.Zero, remaining);
        Assert.Equal(OverlayPoolState.Cold, controller.State);
    }

    [Fact]
    public void UpdatingIdleDestroyTimeoutWhileWarmHidden_DeductsAlreadyElapsedTime()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
        OverlayLifecycleOptions options = new() { IdleDestroyTimeout = TimeSpan.FromMinutes(5) };
        OverlayPoolLifecycleController controller = new(options, clock);

        _ = controller.BeginSession([Primary150]);
        _ = controller.EndSession();

        // 已空闲 3 分钟
        clock.Advance(TimeSpan.FromMinutes(3));

        // 延长到 10 分钟 -> 剩余应为 7 分钟而非 10 分钟
        options.IdleDestroyTimeout = TimeSpan.FromMinutes(10);
        Assert.Equal(TimeSpan.FromMinutes(7), controller.GetRemainingIdleTime());
        Assert.False(controller.TryDestroyIfIdle(out TimeSpan remainingAfterExtend));
        Assert.Equal(TimeSpan.FromMinutes(7), remainingAfterExtend);

        // 缩短到 1 分钟 -> 已超时，应立即触发销毁
        options.IdleDestroyTimeout = TimeSpan.FromMinutes(1);
        Assert.Equal(TimeSpan.Zero, controller.GetRemainingIdleTime());
        Assert.True(controller.TryDestroyIfIdle(out TimeSpan remainingAfterShrink));
        Assert.Equal(TimeSpan.Zero, remainingAfterShrink);
        Assert.Equal(OverlayPoolState.Cold, controller.State);
    }

    [Fact]
    public void DisplayTopologyChanged_WhileWarmHidden_TransitionsImmediatelyToCold()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
        OverlayPoolLifecycleController controller = new(new OverlayLifecycleOptions(), clock);

        _ = controller.BeginSession([Primary150]);
        _ = controller.EndSession();
        Assert.Equal(OverlayPoolState.WarmHidden, controller.State);

        bool destroyed = controller.OnDisplayTopologyChanged();
        Assert.True(destroyed);
        Assert.Equal(OverlayPoolState.Cold, controller.State);

        OverlaySessionActivation next = controller.BeginSession([Primary150, Secondary100]);
        Assert.True(next.NeedsRecreateWindows);
        Assert.True(next.TopologyChanged);
        Assert.Equal(2, controller.CachedTopology.Count);
    }

    [Fact]
    public void DpiChangeBetweenSessions_ForcesWindowRecreation()
    {
        OverlayPoolLifecycleController controller = new();
        _ = controller.BeginSession([Primary150]);
        _ = controller.EndSession();

        MonitorInfo dpiChangedPrimary = Primary150 with { DpiX = 120, DpiY = 120 };
        OverlaySessionActivation next = controller.BeginSession([dpiChangedPrimary]);

        Assert.True(next.NeedsRecreateWindows);
        Assert.True(next.TopologyChanged);
    }

    private sealed class FakeTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = startUtc;
        private long _timestampTicks = startUtc.UtcTicks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public override long GetTimestamp() => _timestampTicks;

        public void Advance(TimeSpan delta)
        {
            _utcNow += delta;
            _timestampTicks += delta.Ticks;
        }

        public void AdvanceMonotonicOnly(TimeSpan delta)
        {
            _timestampTicks += delta.Ticks;
        }

        public void ShiftWallClock(TimeSpan delta)
        {
            _utcNow += delta;
        }
    }
}
