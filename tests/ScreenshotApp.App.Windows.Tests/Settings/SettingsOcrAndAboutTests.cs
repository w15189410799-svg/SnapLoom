using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Ocr;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Settings;

public sealed class SettingsOcrAndAboutTests
{
    [Fact]
    public void SettingsWindow_OcrPage_RendersModesPacksAndDispatchesAllCallbacks()
    {
        RunOnStaThread(() =>
        {
            OcrSettingsTestHost host = new(new AppSettingsSnapshot
            {
                Ocr = new OcrSettingsSnapshot
                {
                    EngineMode = OcrEngineMode.Auto,
                    ActivePackId = "v6-tiny",
                    SummaryStatusText = "状态：高精度已就绪（PP-OCRv6 Tiny · 中英极速）",
                    IsSystemOcrChineseOnly = true,
                    WorkerIdleTimeoutSeconds = 45,
                    PacksDirectoryPath = @"C:\Demo\ocr-packs\packs",
                    Packs =
                    [
                        new OcrPackSettingsItem
                        {
                            PackId = "v6-tiny",
                            DisplayName = "PP-OCRv6 Tiny",
                            Languages = "中英极速 · zh-Hans,en",
                            IsOfficial = true,
                            IsReady = true,
                            IsActive = true,
                            EstimatedSizeText = "约 6~13 MB",
                            StatusBadgeText = "当前使用"
                        },
                        new OcrPackSettingsItem
                        {
                            PackId = "v5-mobile",
                            DisplayName = "PP-OCRv5 Mobile",
                            Languages = "中日英繁 · zh-Hans,zh-Hant,ja,en",
                            IsOfficial = true,
                            IsReady = false,
                            IsMissingFiles = false,
                            EstimatedSizeText = "约 21~27 MB",
                            StatusBadgeText = "未安装"
                        },
                        new OcrPackSettingsItem
                        {
                            PackId = "broken-official",
                            DisplayName = "Broken Official",
                            Languages = "en",
                            IsOfficial = true,
                            IsReady = false,
                            IsMissingFiles = true,
                            EstimatedSizeText = "约 10 MB",
                            StatusBadgeText = "文件不完整"
                        },
                        new OcrPackSettingsItem
                        {
                            PackId = "ko-custom",
                            DisplayName = "Korean Community",
                            Languages = "ko,en",
                            IsOfficial = false,
                            IsReady = true,
                            IsActive = false,
                            EstimatedSizeText = "本地插件包",
                            StatusBadgeText = "已就绪"
                        }
                    ]
                }
            });

            SettingsWindow window = new(host.Bridge);
            try
            {
                window.Show();
                window.NavOcrButton.IsChecked = true;
                Assert.Equal(SettingsNavigationSection.Ocr, window.ActiveSection);
                OcrSettingsView ocrView = Assert.IsType<OcrSettingsView>(window.CurrentOcrView);

                Assert.True(ocrView.ModeAutoRadio.IsChecked);
                // 已有就绪高精度包（v6-tiny / ko-custom）时，即使系统 OCR 仅中文也不应再提示下载
                Assert.Equal(Visibility.Collapsed, ocrView.ChineseOnlyHintBanner.Visibility);
                Assert.Equal(Visibility.Collapsed, ocrView.ActivityProgressCard.Visibility);
                Assert.Equal(4, ocrView.PacksListPanel.Children.Count);

                // 模式切换
                ocrView.ModeHighAccuracyRadio.IsChecked = true;
                ocrView.ModeSystemOnlyRadio.IsChecked = true;
                Assert.Equal([OcrEngineMode.HighAccuracyOnnx, OcrEngineMode.SystemWinRt], host.SelectedModes);

                // 卡片按钮回调
                Button activeBtn = FindButtonByTag(ocrView.PacksListPanel, "active:v6-tiny");
                Assert.False(activeBtn.IsEnabled);

                Click(FindButtonByTag(ocrView.PacksListPanel, "download:v5-mobile"));
                Click(FindButtonByTag(ocrView.PacksListPanel, "repair:broken-official"));
                Click(FindButtonByTag(ocrView.PacksListPanel, "activate:ko-custom"));
                Click(FindButtonByTag(ocrView.PacksListPanel, "uninstall:ko-custom"));
                Assert.Equal(["v5-mobile", "broken-official"], host.DownloadOrRepairPackIds);
                Assert.Equal(["ko-custom"], host.ActivatedPackIds);
                Assert.Equal(["ko-custom"], host.UninstalledPackIds);

                // 本地导入、打开目录与刷新
                Click(ocrView.ImportPackButton);
                Click(ocrView.OpenPacksDirectoryButton);
                Click(ocrView.RefreshPacksButton);
                Assert.Equal(1, host.ImportCount);
                Assert.Equal(1, host.OpenPacksDirCount);
                Assert.Equal(1, host.RefreshCount);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void SettingsWindow_OcrPage_WhenBusy_ShowsProgressEnablesCancelAndDisablesMutationButtons()
    {
        RunOnStaThread(() =>
        {
            OcrSettingsTestHost host = new(new AppSettingsSnapshot
            {
                Ocr = new OcrSettingsSnapshot
                {
                    IsBusy = true,
                    ActivityLabel = "正在下载 / 校验 PP-OCRv6 Tiny",
                    ProgressPercent = 42.0,
                    ProgressDetailText = "42%（文件 2/5）",
                    CanCancelActivity = true,
                    Packs =
                    [
                        new OcrPackSettingsItem
                        {
                            PackId = "v6-tiny",
                            DisplayName = "PP-OCRv6 Tiny",
                            Languages = "中英极速",
                            IsOfficial = true,
                            IsReady = false
                        },
                        new OcrPackSettingsItem
                        {
                            PackId = "v5-mobile",
                            DisplayName = "PP-OCRv5 Mobile",
                            Languages = "中日英繁",
                            IsOfficial = true,
                            IsReady = true,
                            IsActive = false
                        }
                    ]
                }
            });

            SettingsWindow window = new(host.Bridge, SettingsNavigationSection.Ocr);
            try
            {
                window.Show();
                OcrSettingsView ocrView = Assert.IsType<OcrSettingsView>(window.CurrentOcrView);

                Assert.Equal(Visibility.Visible, ocrView.ActivityProgressCard.Visibility);
                Assert.False(ocrView.ActivityProgressBar.IsIndeterminate);
                Assert.Equal(42.0, ocrView.ActivityProgressBar.Value);
                Assert.Equal("42%（文件 2/5）", ocrView.ActivityDetailText.Text);
                Assert.True(ocrView.CancelActivityButton.IsEnabled);
                Assert.False(ocrView.ImportPackButton.IsEnabled);

                ocrView.ActivityProgressBar.ApplyTemplate();
                ocrView.ActivityProgressBar.UpdateLayout();
                Border determinateFill = Assert.IsType<Border>(
                    ocrView.ActivityProgressBar.Template.FindName("DeterminateFill", ocrView.ActivityProgressBar));
                Border glowRect = Assert.IsType<Border>(
                    ocrView.ActivityProgressBar.Template.FindName("PART_GlowRect", ocrView.ActivityProgressBar));
                Assert.Equal(Visibility.Visible, determinateFill.Visibility);
                Assert.Equal(Visibility.Collapsed, glowRect.Visibility);

                Assert.False(FindButtonByTag(ocrView.PacksListPanel, "download:v6-tiny").IsEnabled);
                Assert.False(FindButtonByTag(ocrView.PacksListPanel, "activate:v5-mobile").IsEnabled);
                Assert.False(FindButtonByTag(ocrView.PacksListPanel, "uninstall:v5-mobile").IsEnabled);

                Click(ocrView.CancelActivityButton);
                Assert.Equal(1, host.CancelCount);

                // 不确定进度阶段（ProgressPercent == null）：必须隐藏满宽静态条并显示 PART_GlowRect 动画层
                host.Snapshot = host.Snapshot with
                {
                    Ocr = host.Snapshot.Ocr with { ProgressPercent = null, CanCancelActivity = false }
                };
                host.Bridge.NotifyStateChanged();
                ocrView.ActivityProgressBar.UpdateLayout();
                Assert.True(ocrView.ActivityProgressBar.IsIndeterminate);
                Assert.Equal(Visibility.Collapsed, determinateFill.Visibility);
                Assert.Equal(Visibility.Visible, glowRect.Visibility);
                Assert.Equal(Visibility.Collapsed, ocrView.CancelActivityButton.Visibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void SettingsWindow_AboutPage_RendersBrandMetadataAndRejectsNonHttpsUrls()
    {
        RunOnStaThread(() =>
        {
            OcrSettingsTestHost host = new(new AppSettingsSnapshot
            {
                AppVersion = "1.5.0",
                BrandName = "SnapLoom",
                RepositoryUrl = "https://github.com/w15189410799-svg/SnapLoom",
                LicenseName = "GNU GPL-3.0"
            });

            SettingsWindow window = new(host.Bridge, SettingsNavigationSection.About);
            try
            {
                window.Show();
                Assert.Equal("SnapLoom", window.SidebarBrandText.Text);
                Assert.Equal("SnapLoom 设置", window.Title);
                Assert.Equal("v1.5.0", window.VersionBadgeText.Text);
                Assert.Equal(SettingsNavigationSection.About, window.ActiveSection);

                AboutSettingsView about = Assert.IsType<AboutSettingsView>(window.CurrentAboutView);
                Assert.Equal("SnapLoom", about.BrandNameText.Text);
                Assert.Equal("v1.5.0", about.AboutVersionBadgeText.Text);
                Assert.Contains("GPL-3.0", about.LicenseBadgeText.Text, StringComparison.Ordinal);

                Click(about.OpenRepositoryButton);
                Click(about.OpenIssuesButton);
                Click(about.OpenConfigDirectoryButton);
                Assert.Equal(
                    [
                        "https://github.com/w15189410799-svg/SnapLoom",
                        "https://github.com/w15189410799-svg/SnapLoom/issues"
                    ],
                    host.OpenedUrls);
                Assert.Equal(1, host.OpenConfigDirCount);

                // 非 https:// 链接守卫必须全部拦截
                Assert.False(about.TryTriggerExternalUrl("http://github.com/w15189410799-svg/SnapLoom"));
                Assert.False(about.TryTriggerExternalUrl("file:///C:/Windows/System32/calc.exe"));
                Assert.False(about.TryTriggerExternalUrl("javascript:alert(1)"));
                Assert.False(about.TryTriggerExternalUrl("   "));
                Assert.Equal(2, host.OpenedUrls.Count);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void OcrTrayController_StateChanged_FiresOnSwitchAndSettingsWindowCloseLeavesZeroSubscribers()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_OcrState_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            OcrPackLocator locator = OcrPackLocator.CreateForRoot(tempDir, OcrPackCatalog.OfficialPacks);
            SeedReadyPacks(locator);

            using OcrEngineRouter router = new(
                new StubOcrService(),
                new StubOcrService(),
                OcrEngineMode.Auto);
            using HttpClient httpClient = new(new StubHttpHandler());
            OcrPackManager manager = new(OcrPackCatalog.Default, locator, httpClient);
            using OcrTrayController controller = new(
                router,
                locator,
                manager,
                persistEngineMode: static _ => { },
                isSystemChineseOnlyProvider: () => false);

            int controllerStateEvents = 0;
            void OnControllerChanged() => controllerStateEvents++;

            controller.StateChanged += OnControllerChanged;
            controller.SelectEngineMode(OcrEngineMode.HighAccuracyOnnx);
            controller.SelectActivePack("v5-mobile");
            Assert.Equal(2, controllerStateEvents);

            OcrSettingsSnapshot snap = controller.BuildSettingsSnapshot(45);
            Assert.Equal(OcrEngineMode.HighAccuracyOnnx, snap.EngineMode);
            Assert.Equal("v5-mobile", snap.ActivePackId);
            Assert.Contains(snap.Packs, p => p.PackId == "v5-mobile" && p.IsActive && p.IsReady);
            controller.StateChanged -= OnControllerChanged;

            // 模拟 App.Settings 订阅生命周期：关窗退订后控制器与桥接均无残留订阅
            RunOnStaThread(() =>
            {
                OcrSettingsTestHost host = new(new AppSettingsSnapshot { Ocr = controller.BuildSettingsSnapshot(45) });
                void Forward() => host.Bridge.NotifyStateChanged();
                controller.StateChanged += Forward;

                SettingsWindow window = new(host.Bridge, SettingsNavigationSection.Ocr);
                window.Closed += (_, _) => controller.StateChanged -= Forward;
                window.Show();
                Assert.True(controller.HasStateChangedSubscribers);
                Assert.True(host.Bridge.HasStateChangedSubscribers);

                window.Close();
                Assert.False(controller.HasStateChangedSubscribers);
                Assert.False(host.Bridge.HasStateChangedSubscribers);
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SettingsWindow_OcrPage_ChineseOnlyHintBanner_HidesAsSoonAsAnyPackIsReady()
    {
        RunOnStaThread(() =>
        {
            OcrSettingsTestHost host = new(new AppSettingsSnapshot
            {
                Ocr = new OcrSettingsSnapshot
                {
                    IsSystemOcrChineseOnly = true,
                    Packs =
                    [
                        new OcrPackSettingsItem
                        {
                            PackId = "v6-tiny",
                            DisplayName = "PP-OCRv6 Tiny",
                            IsOfficial = true,
                            IsReady = false,
                            IsMissingFiles = false
                        },
                        new OcrPackSettingsItem
                        {
                            PackId = "v5-mobile",
                            DisplayName = "PP-OCRv5 Mobile",
                            IsOfficial = true,
                            IsReady = false,
                            IsMissingFiles = true
                        }
                    ]
                }
            });

            SettingsWindow window = new(host.Bridge, SettingsNavigationSection.Ocr);
            try
            {
                window.Show();
                OcrSettingsView ocrView = Assert.IsType<OcrSettingsView>(window.CurrentOcrView);
                Assert.Equal(Visibility.Visible, ocrView.ChineseOnlyHintBanner.Visibility);

                // 安装并就绪任一高精度包后，下载引导条必须立即隐藏
                host.Snapshot = host.Snapshot with
                {
                    Ocr = host.Snapshot.Ocr with
                    {
                        Packs =
                        [
                            new OcrPackSettingsItem
                            {
                                PackId = "v6-tiny",
                                DisplayName = "PP-OCRv6 Tiny",
                                IsOfficial = true,
                                IsReady = true,
                                IsActive = true
                            }
                        ]
                    }
                };
                host.Bridge.NotifyStateChanged();
                Assert.Equal(Visibility.Collapsed, ocrView.ChineseOnlyHintBanner.Visibility);

                // 系统非仅中文且无包时同样保持隐藏
                host.Snapshot = host.Snapshot with
                {
                    Ocr = host.Snapshot.Ocr with { IsSystemOcrChineseOnly = false, Packs = [] }
                };
                host.Bridge.NotifyStateChanged();
                Assert.Equal(Visibility.Collapsed, ocrView.ChineseOnlyHintBanner.Visibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task OcrTrayController_StaleProgressCallback_IsRejectedDuringAndAfterActivity()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_OcrRace_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            OcrPackLocator locator = OcrPackLocator.CreateForRoot(tempDir, OcrPackCatalog.OfficialPacks);
            using OcrEngineRouter router = new(new StubOcrService(), new StubOcrService(), OcrEngineMode.Auto);
            BlockingHttpHandler blockingHandler = new();
            using HttpClient httpClient = new(blockingHandler);
            OcrPackManager manager = new(OcrPackCatalog.Default, locator, httpClient);
            using OcrTrayController controller = new(
                router,
                locator,
                manager,
                persistEngineMode: static _ => { },
                isSystemChineseOnlyProvider: () => false);

            int stateEvents = 0;
            controller.StateChanged += () => Interlocked.Increment(ref stateEvents);

            // 1. 空闲态下来自过期活动的迟到进度必须直接丢弃
            using CancellationTokenSource staleCts = new();
            OcrPackTransferProgress staleProgress = new(5, 5, 100, 100, "done.onnx", Stage: "Installing");
            Assert.False(controller.TryReportProgressForOwner(staleCts, staleProgress));
            Assert.Equal(0, Volatile.Read(ref stateEvents));
            Assert.Null(controller.BuildSettingsSnapshot(45).ProgressPercent);

            // 2. 启动新下载活动期间，旧 CTS 的迟到 100%/Installing 进度不能污染当前活动快照
            Task downloadTask = controller.StartDownloadOrRepairAsync("v6-tiny");
            await blockingHandler.RequestEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            int eventsBeforeStale = Volatile.Read(ref stateEvents);
            Assert.False(controller.TryReportProgressForOwner(staleCts, staleProgress));
            Assert.Equal(eventsBeforeStale, Volatile.Read(ref stateEvents));
            OcrSettingsSnapshot busySnap = controller.BuildSettingsSnapshot(45);
            Assert.True(busySnap.IsBusy);
            Assert.Equal(0.0, busySnap.ProgressPercent);

            // 3. 取消并等待活动结束后，再次收到旧 CTS 进度仍必须被丢弃且快照保持空闲
            controller.CancelActiveTransfer();
            await downloadTask.WaitAsync(TimeSpan.FromSeconds(5));

            int eventsAfterFinish = Volatile.Read(ref stateEvents);
            Assert.False(controller.TryReportProgressForOwner(staleCts, staleProgress));
            Assert.Equal(eventsAfterFinish, Volatile.Read(ref stateEvents));
            OcrSettingsSnapshot idleSnap = controller.BuildSettingsSnapshot(45);
            Assert.False(idleSnap.IsBusy);
            Assert.Null(idleSnap.ProgressPercent);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static Button FindButtonByTag(DependencyObject root, string expectedTag)
    {
        Queue<DependencyObject> queue = new();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            DependencyObject current = queue.Dequeue();
            if (current is Button button && string.Equals(button.Tag as string, expectedTag, StringComparison.Ordinal))
            {
                return button;
            }

            if (current is Panel panel)
            {
                foreach (UIElement child in panel.Children)
                {
                    queue.Enqueue(child);
                }
            }
            else if (current is Decorator decorator && decorator.Child is not null)
            {
                queue.Enqueue(decorator.Child);
            }
            else if (current is ContentControl { Content: DependencyObject contentObj })
            {
                queue.Enqueue(contentObj);
            }
            else
            {
                int count = VisualTreeHelper.GetChildrenCount(current);
                for (int i = 0; i < count; i++)
                {
                    queue.Enqueue(VisualTreeHelper.GetChild(current, i));
                }
            }
        }

        throw new InvalidOperationException($"Button with Tag '{expectedTag}' not found.");
    }

    private static void SeedReadyPacks(OcrPackLocator locator)
    {
        Directory.CreateDirectory(locator.RuntimeDirectory);
        File.WriteAllBytes(Path.Combine(locator.RuntimeDirectory, OcrPackLocator.OnnxRuntimeFileName), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(locator.RuntimeDirectory, OcrPackLocator.ClsModelFileName), [4, 5, 6]);

        string v6Dir = locator.GetPackDirectory("v6-tiny");
        Directory.CreateDirectory(v6Dir);
        File.WriteAllBytes(Path.Combine(v6Dir, OcrPackLocator.DetModelFileName), [1]);
        File.WriteAllBytes(Path.Combine(v6Dir, OcrPackLocator.RecModelFileName), [2]);
        File.WriteAllText(Path.Combine(v6Dir, OcrPackLocator.DictFileName), "a\n");

        string v5Dir = locator.GetPackDirectory("v5-mobile");
        Directory.CreateDirectory(v5Dir);
        File.WriteAllBytes(Path.Combine(v5Dir, "ch_PP-OCRv5_det_mobile.onnx"), [1]);
        File.WriteAllBytes(Path.Combine(v5Dir, "ch_PP-OCRv5_rec_mobile.onnx"), [2]);
        File.WriteAllText(Path.Combine(v5Dir, "ppocrv5_dict.txt"), "a\n");
    }

    private sealed class OcrSettingsTestHost
    {
        public AppSettingsSnapshot Snapshot { get; set; }
        public List<OcrEngineMode> SelectedModes { get; } = [];
        public List<string> ActivatedPackIds { get; } = [];
        public List<string> DownloadOrRepairPackIds { get; } = [];
        public List<string> UninstalledPackIds { get; } = [];
        public List<string> OpenedUrls { get; } = [];
        public int ImportCount { get; private set; }
        public int CancelCount { get; private set; }
        public int OpenPacksDirCount { get; private set; }
        public int RefreshCount { get; private set; }
        public int OpenConfigDirCount { get; private set; }
        public SettingsWindowBridge Bridge { get; }

        public OcrSettingsTestHost(AppSettingsSnapshot initialSnapshot)
        {
            Snapshot = initialSnapshot;
            Bridge = new SettingsWindowBridge
            {
                GetSnapshot = () => Snapshot,
                TryApplyCaptureHotkey = static _ => (true, string.Empty),
                SetIdleDestroyTimeout = static _ => { },
                DestroyWarmWindowsNow = static () => { },
                SetStartupEnabled = static _ => (true, null),
                TogglePrivilegeMode = static () => { },
                OpenConfigDirectory = () => OpenConfigDirCount++,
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
                SelectOcrEngineMode = mode => SelectedModes.Add(mode),
                SelectOcrActivePack = id => ActivatedPackIds.Add(id),
                DownloadOrRepairOcrPack = id => DownloadOrRepairPackIds.Add(id),
                UninstallOcrPack = id => UninstalledPackIds.Add(id),
                ImportOcrPackFromDirectory = () => ImportCount++,
                CancelOcrPackActivity = () => CancelCount++,
                OpenOcrPacksDirectory = () => OpenPacksDirCount++,
                RefreshOcrPacks = () => RefreshCount++,
                OpenExternalUrl = url => OpenedUrls.Add(url)
            };
        }
    }

    private sealed class StubOcrService : IOcrService
    {
        public OcrAvailability GetAvailability() => new(true, "zh-Hans", "Stub OCR");

        public Task<OcrRecognitionResult> RecognizeAsync(OcrImageInput image, CancellationToken cancellationToken = default) =>
            Task.FromResult(OcrRecognitionResult.Success("zh-Hans", []));
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private sealed class BlockingHttpHandler : HttpMessageHandler
    {
        public TaskCompletionSource RequestEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            RequestEntered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }
}
