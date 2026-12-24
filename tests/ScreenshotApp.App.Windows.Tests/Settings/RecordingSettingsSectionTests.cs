using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Settings;

public sealed partial class RecordingSettingsSectionTests
{
    [Fact]
    public void SettingsWindow_LazyProbesRecordingEnvironmentOnlyOnCaptureTabAndReprobesOnClick()
    {
        RunOnStaThread(() =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            RecordingEnvironmentSnapshot[] probeSequence =
            [
                new(
                    IsProbed: true,
                    IsMp4Available: true,
                    HasHardwareH264Encoder: true,
                    HasSoftwareH264Encoder: true,
                    MissingMediaFeaturePack: false,
                    DiagnosticSummary: "Media Foundation H.264 可用（硬件编码器: 1，软件编码器: 1）。"),
                new(
                    IsProbed: true,
                    IsMp4Available: true,
                    HasHardwareH264Encoder: false,
                    HasSoftwareH264Encoder: true,
                    MissingMediaFeaturePack: false,
                    DiagnosticSummary: "Media Foundation H.264 可用（硬件编码器: 0，软件编码器: 1）。"),
                new(
                    IsProbed: true,
                    IsMp4Available: false,
                    HasHardwareH264Encoder: false,
                    HasSoftwareH264Encoder: false,
                    MissingMediaFeaturePack: true,
                    DiagnosticSummary: "未检测到 mfplat.dll，当前系统可能缺少 Windows Media Feature Pack（Windows N/KN），建议安装后重试或改用 GIF 录制。")
            ];

            int probeCalls = 0;
            RecordingTestHost host = new(
                new AppSettingsSnapshot
                {
                    DefaultRecordingOutputDirectoryPath = @"C:\Users\Demo\Videos\SnapLoom"
                },
                probeHandler: () =>
                {
                    int idx = Math.Min(probeCalls, probeSequence.Length - 1);
                    probeCalls++;
                    return probeSequence[idx];
                });

            SettingsWindow window = new(host.Bridge, SettingsNavigationSection.General);
            try
            {
                window.Show();

                // 1. 严格维持 7 页签、默认版本徽章为 v2.1.0；停留在 General 页签时绝不主动探测
                Assert.Equal(7, window.NavigationStack.Children.OfType<RadioButton>().Count());
                Assert.Equal("v2.1.0", window.VersionBadgeText.Text);
                Assert.Equal(0, probeCalls);
                Assert.Null(window.CurrentCaptureView);

                // 2. 切到第 2 页签「采拍与导出」触发一次按需异步探测 -> 完成后展示绿徽章：硬件加速就绪
                window.NavigateTo(SettingsNavigationSection.Capture);
                Assert.Contains("区域录屏", window.PageSubtitleText.Text, StringComparison.Ordinal);

                CaptureSettingsView capture = Assert.IsType<CaptureSettingsView>(window.CurrentCaptureView);
                RecordingSettingsSection recording = Assert.IsType<RecordingSettingsSection>(capture.RecordingSection);
                PumpUntilTaskCompletes(recording.ActiveEnvironmentProbeTaskForTesting);
                Assert.Equal(1, probeCalls);
                Assert.Equal("H.264 硬件加速就绪", recording.EnvironmentStatusBadgeText.Text);
                Assert.Contains("硬件编码器: 1", recording.EnvironmentSummaryText.Text, StringComparison.Ordinal);

                // 3. 切回其他页签再返回或常规状态刷新时复用缓存，不重复探测
                host.Bridge.NotifyStateChanged();
                window.NavigateTo(SettingsNavigationSection.About);
                window.NavigateTo(SettingsNavigationSection.Capture);
                Assert.Equal(1, probeCalls);

                // 4. 点击「重新检测」-> 异步重探并切到软件编码态
                Click(recording.ReprobeEnvironmentButton);
                PumpUntilTaskCompletes(recording.ActiveEnvironmentProbeTaskForTesting);
                Assert.Equal(2, probeCalls);
                Assert.Equal("H.264 软件编码可用", recording.EnvironmentStatusBadgeText.Text);
                Assert.Contains("硬件编码器: 0", recording.EnvironmentSummaryText.Text, StringComparison.Ordinal);

                // 5. 再次点击「重新检测」-> 缺少 Media Feature Pack 警告态
                Click(recording.ReprobeEnvironmentButton);
                PumpUntilTaskCompletes(recording.ActiveEnvironmentProbeTaskForTesting);
                Assert.Equal(3, probeCalls);
                Assert.Equal("MP4 不可用（可录 GIF）", recording.EnvironmentStatusBadgeText.Text);
                Assert.Contains("Media Feature Pack", recording.EnvironmentSummaryText.Text, StringComparison.Ordinal);
                Assert.Contains("GIF", recording.EnvironmentSummaryText.Text, StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
            }

            // 6. 关窗零残留
            Assert.Null(window.CurrentCaptureView);
            Assert.False(host.Bridge.HasStateChangedSubscribers);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    [Fact]
    public void RecordingSettingsSection_AsyncProbe_IsNonBlockingUsesCacheSupportsForceRefreshAndDiscardsCallbackAfterClose()
    {
        RunOnStaThread(() =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            List<bool> forceRefreshCalls = [];
            TaskCompletionSource<RecordingEnvironmentSnapshot> firstProbeTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<RecordingEnvironmentSnapshot> reprobeTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<RecordingEnvironmentSnapshot> closeRaceTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

            int asyncCallIndex = 0;
            RecordingTestHost host = new(
                new AppSettingsSnapshot
                {
                    DefaultRecordingOutputDirectoryPath = @"C:\Users\Demo\Videos\SnapLoom"
                },
                asyncProbeHandler: (forceRefresh, _) =>
                {
                    forceRefreshCalls.Add(forceRefresh);
                    int idx = Interlocked.Increment(ref asyncCallIndex);
                    return idx switch
                    {
                        1 => firstProbeTcs.Task,
                        2 => reprobeTcs.Task,
                        _ => closeRaceTcs.Task
                    };
                });

            SettingsWindow window = new(host.Bridge, SettingsNavigationSection.General);
            try
            {
                window.Show();
                Assert.Empty(forceRefreshCalls);

                // 1. 首次切入 Capture 页：立即非阻塞返回，徽章立显「检测中…」，按钮防重入禁用
                window.NavigateTo(SettingsNavigationSection.Capture);
                CaptureSettingsView capture = Assert.IsType<CaptureSettingsView>(window.CurrentCaptureView);
                RecordingSettingsSection recording = Assert.IsType<RecordingSettingsSection>(capture.RecordingSection);

                Assert.Equal([false], forceRefreshCalls);
                Assert.True(recording.IsProbingEnvironment);
                Assert.Equal("检测中…", recording.EnvironmentStatusBadgeText.Text);
                Assert.False(recording.ReprobeEnvironmentButton.IsEnabled);

                // 2. 探测返回后自动刷新 UI 并恢复「重新检测」按钮
                firstProbeTcs.SetResult(new RecordingEnvironmentSnapshot(
                    IsProbed: true,
                    IsMp4Available: true,
                    HasHardwareH264Encoder: true,
                    HasSoftwareH264Encoder: true,
                    DiagnosticSummary: "硬件编码器可用"));
                PumpUntilTaskCompletes(recording.ActiveEnvironmentProbeTaskForTesting);

                Assert.False(recording.IsProbingEnvironment);
                Assert.True(recording.ReprobeEnvironmentButton.IsEnabled);
                Assert.Equal("H.264 硬件加速就绪", recording.EnvironmentStatusBadgeText.Text);

                // 3. 点击「重新检测」必须传 forceRefresh=true，并立即进入「检测中…」
                Click(recording.ReprobeEnvironmentButton);
                Assert.Equal([false, true], forceRefreshCalls);
                Assert.True(recording.IsProbingEnvironment);
                Assert.Equal("检测中…", recording.EnvironmentStatusBadgeText.Text);
                Assert.False(recording.ReprobeEnvironmentButton.IsEnabled);

                reprobeTcs.SetResult(new RecordingEnvironmentSnapshot(
                    IsProbed: true,
                    IsMp4Available: true,
                    HasHardwareH264Encoder: false,
                    HasSoftwareH264Encoder: true,
                    DiagnosticSummary: "软件编码器可用"));
                PumpUntilTaskCompletes(recording.ActiveEnvironmentProbeTaskForTesting);

                Assert.False(recording.IsProbingEnvironment);
                Assert.Equal("H.264 软件编码可用", recording.EnvironmentStatusBadgeText.Text);

                // 4. 探测进行中直接关闭设置窗 -> 随后回调完成必须安全丢弃、零异常、不覆盖已清理状态
                Click(recording.ReprobeEnvironmentButton);
                Assert.Equal([false, true, true], forceRefreshCalls);
                Task inFlightProbe = recording.ActiveEnvironmentProbeTaskForTesting;
                window.Close();

                closeRaceTcs.SetResult(new RecordingEnvironmentSnapshot(
                    IsProbed: true,
                    IsMp4Available: false,
                    HasHardwareH264Encoder: false,
                    HasSoftwareH264Encoder: false,
                    DiagnosticSummary: "迟到结果必须被丢弃"));
                PumpUntilTaskCompletes(inFlightProbe);
                Assert.Null(recording.CachedEnvironment);
            }
            finally
            {
                if (window.IsLoaded)
                {
                    window.Close();
                }
            }

            // 5. 若快照已携带进程级缓存（IsProbed == true），重开设置窗直奔 Capture 页应零探测秒显
            int cachedHostProbeCalls = 0;
            RecordingTestHost cachedHost = new(
                new AppSettingsSnapshot
                {
                    RecordingEnvironment = new RecordingEnvironmentSnapshot(
                        IsProbed: true,
                        IsMp4Available: true,
                        HasHardwareH264Encoder: true,
                        HasSoftwareH264Encoder: true,
                        DiagnosticSummary: "进程级缓存命中")
                },
                asyncProbeHandler: (_, _) =>
                {
                    Interlocked.Increment(ref cachedHostProbeCalls);
                    return Task.FromResult(new RecordingEnvironmentSnapshot(IsProbed: true));
                });

            SettingsWindow cachedWindow = new(cachedHost.Bridge, SettingsNavigationSection.Capture);
            try
            {
                cachedWindow.Show();
                RecordingSettingsSection cachedSection = Assert.IsType<RecordingSettingsSection>(
                    Assert.IsType<CaptureSettingsView>(cachedWindow.CurrentCaptureView).RecordingSection);
                Assert.Equal(0, cachedHostProbeCalls);
                Assert.False(cachedSection.IsProbingEnvironment);
                Assert.Equal("H.264 硬件加速就绪", cachedSection.EnvironmentStatusBadgeText.Text);
                Assert.Equal("进程级缓存命中", cachedSection.EnvironmentSummaryText.Text);
            }
            finally
            {
                cachedWindow.Close();
            }

            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    internal static void PumpUntilTaskCompletes(Task task, int timeoutMs = 5000)
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        long deadline = Environment.TickCount64 + timeoutMs;
        while (!task.IsCompleted && Environment.TickCount64 < deadline)
        {
            dispatcher.Invoke(static () => { }, DispatcherPriority.Background);
            Thread.Sleep(5);
        }

        Assert.True(task.IsCompleted, "Timed out waiting for async recording environment probe task.");
        task.GetAwaiter().GetResult();
        dispatcher.Invoke(static () => { }, DispatcherPriority.Background);
    }

    internal sealed class RecordingTestHost
    {
        public AppSettingsSnapshot Snapshot { get; set; }
        public List<RecordingPreferences> UpdatedPreferences { get; } = [];
        public int BrowseDirCalls { get; private set; }
        public int OpenDirCalls { get; private set; }
        public string? NextBrowsedDirectory { get; set; } = @"D:\Recordings\SnapLoom";
        public SettingsWindowBridge Bridge { get; }

        public RecordingTestHost(
            AppSettingsSnapshot initialSnapshot,
            Func<RecordingEnvironmentSnapshot>? probeHandler = null,
            Func<bool, CancellationToken, Task<RecordingEnvironmentSnapshot>>? asyncProbeHandler = null)
        {
            Snapshot = initialSnapshot;
            Bridge = new SettingsWindowBridge
            {
                GetSnapshot = () => Snapshot,
                TryApplyCaptureHotkey = static _ => (true, "已生效"),
                SetIdleDestroyTimeout = static _ => { },
                DestroyWarmWindowsNow = static () => { },
                SetStartupEnabled = static _ => (true, null),
                TogglePrivilegeMode = static () => { },
                OpenConfigDirectory = static () => { },
                UpdateQueuePreferences = static _ => { },
                ShowQueueDock = static () => { },
                ClearQueue = static () => { },
                UpdateScrollingPreferences = static _ => { },
                UpdatePinPreferences = static _ => { },
                SavePinWorkspace = static () => { },
                RestorePinWorkspace = static () => { },
                ClearPinWorkspace = static () => { },
                DockAllPins = static () => { },
                UndockAllPins = static () => { },
                DisableAllPinClickThrough = static () => { },
                UpdatePrivacyPreferences = static _ => { },
                UpdateRecordingPreferences = prefs =>
                {
                    UpdatedPreferences.Add(prefs);
                    Snapshot = Snapshot with { RecordingPreferences = prefs };
                    Bridge!.NotifyStateChanged();
                },
                BrowseRecordingOutputDirectory = () =>
                {
                    BrowseDirCalls++;
                    return NextBrowsedDirectory;
                },
                OpenRecordingOutputDirectory = () => OpenDirCalls++,
                ProbeRecordingEnvironment = probeHandler,
                ProbeRecordingEnvironmentAsync = asyncProbeHandler
            };
        }
    }
}
