using System.Diagnostics;
using ScreenshotApp.OcrWorker;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Ocr;

public sealed class OcrMultiPackWorkerTests
{
    [Fact]
    public void WorkerCliOptions_BackwardCompatibleAndSupportsMultiPresetAndRejectsUnsafeInputs()
    {
        // 1. 仅传旧 --pack-dir 时完全向后兼容
        Assert.True(WorkerCliOptions.TryParse(
            ["--pipe=p1", "--pack-dir=C:\\packs\\v6-tiny"],
            out WorkerCliOptions? legacy,
            out string? legacyErr));
        Assert.Null(legacyErr);
        Assert.NotNull(legacy);
        Assert.Equal("C:\\packs\\v6-tiny", legacy.EffectiveRuntimeDirectory);
        Assert.Equal(OcrModelPreset.PPOCRv6Tiny, legacy.ModelPreset);
        Assert.Equal(WorkerCliOptions.DefaultV6TinyDetFileName, legacy.DetModelFileName);
        Assert.Equal(WorkerCliOptions.DefaultV6TinyRecFileName, legacy.RecModelFileName);
        Assert.Equal(WorkerCliOptions.DefaultV6TinyDictFileName, legacy.DictFileName);
        Assert.Equal(WorkerCliOptions.DefaultClsFileName, legacy.ClsModelFileName);

        // 2. 传入 --runtime-dir + --preset=PPOCRv5 自动默认 v5 模型文件名
        Assert.True(WorkerCliOptions.TryParse(
            ["--pipe=p2", "--runtime-dir=C:\\ocr\\runtime", "--pack-dir=C:\\ocr\\packs\\v5-mobile", "--preset=PPOCRv5"],
            out WorkerCliOptions? v5Default,
            out string? v5Err));
        Assert.Null(v5Err);
        Assert.NotNull(v5Default);
        Assert.Equal("C:\\ocr\\runtime", v5Default.EffectiveRuntimeDirectory);
        Assert.Equal(OcrModelPreset.PPOCRv5, v5Default.ModelPreset);
        Assert.Equal(WorkerCliOptions.DefaultV5DetFileName, v5Default.DetModelFileName);
        Assert.Equal(WorkerCliOptions.DefaultV5RecFileName, v5Default.RecModelFileName);
        Assert.Equal(WorkerCliOptions.DefaultV5DictFileName, v5Default.DictFileName);

        // 3. 显式传入自定义文件名（社区 pack.json 场景）
        Assert.True(WorkerCliOptions.TryParse(
            [
                "--pipe=p3",
                "--runtime-dir=C:\\ocr\\runtime",
                "--pack-dir=C:\\ocr\\packs\\ko",
                "--preset=PPOCRv5",
                "--det=ko_det.onnx",
                "--rec=ko_rec.onnx",
                "--dict=ko_dict.txt",
                "--cls=ko_cls.onnx"
            ],
            out WorkerCliOptions? custom,
            out string? customErr));
        Assert.Null(customErr);
        Assert.NotNull(custom);
        Assert.Equal("ko_det.onnx", custom.DetModelFileName);
        Assert.Equal("ko_rec.onnx", custom.RecModelFileName);
        Assert.Equal("ko_dict.txt", custom.DictFileName);
        Assert.Equal("ko_cls.onnx", custom.ClsModelFileName);

        // 4. 非法 --preset 与路径穿越文件名必须拦截拒绝
        Assert.False(WorkerCliOptions.TryParse(["--pipe=p4", "--pack-dir=C:\\p", "--preset=UnknownPreset"], out _, out string? badPresetErr));
        Assert.Contains("preset", badPresetErr, StringComparison.OrdinalIgnoreCase);

        Assert.False(WorkerCliOptions.TryParse(["--pipe=p5", "--pack-dir=C:\\p", "--preset=1"], out _, out _));
        Assert.False(WorkerCliOptions.TryParse(["--pipe=p6", "--pack-dir=C:\\p", "--det=../evil.onnx"], out _, out string? badDetErr));
        Assert.Contains("--det", badDetErr, StringComparison.OrdinalIgnoreCase);
        Assert.False(WorkerCliOptions.TryParse(["--pipe=p7", "--pack-dir=C:\\p", "--rec=sub\\evil.onnx"], out _, out _));
    }

    [Fact]
    public void OutOfProcessOcrOptions_BuildWorkerStartInfo_EmitsRuntimePresetAndModelFileArguments()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_StartInfo_{Guid.NewGuid():N}");
        try
        {
            OcrPackLocator locator = OcrPackLocator.CreateForRoot(tempRoot);
            Directory.CreateDirectory(locator.RuntimeDirectory);
            File.WriteAllBytes(Path.Combine(locator.RuntimeDirectory, OcrPackLocator.OnnxRuntimeFileName), [1]);
            File.WriteAllBytes(Path.Combine(locator.RuntimeDirectory, OcrPackLocator.ClsModelFileName), [2]);

            string v5Dir = locator.GetPackDirectory("v5-mobile");
            Directory.CreateDirectory(v5Dir);
            File.WriteAllBytes(Path.Combine(v5Dir, "ch_PP-OCRv5_det_mobile.onnx"), [1]);
            File.WriteAllBytes(Path.Combine(v5Dir, "ch_PP-OCRv5_rec_mobile.onnx"), [2]);
            File.WriteAllText(Path.Combine(v5Dir, "ppocrv5_dict.txt"), "あ\n");

            OutOfProcessOcrOptions options = new()
            {
                PackLocator = locator,
                ActivePackId = "v5-mobile"
            };

            ProcessStartInfo startInfo = options.BuildWorkerStartInfo("test-pipe", "v5-mobile");
            Assert.Contains($"--pack-dir={v5Dir}", startInfo.ArgumentList);
            Assert.Contains($"--runtime-dir={locator.RuntimeDirectory}", startInfo.ArgumentList);
            Assert.Contains("--preset=PPOCRv5", startInfo.ArgumentList);
            Assert.Contains("--det=ch_PP-OCRv5_det_mobile.onnx", startInfo.ArgumentList);
            Assert.Contains("--rec=ch_PP-OCRv5_rec_mobile.onnx", startInfo.ArgumentList);
            Assert.Contains("--dict=ppocrv5_dict.txt", startInfo.ArgumentList);
            Assert.Contains($"--cls={OcrPackLocator.ClsModelFileName}", startInfo.ArgumentList);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task OutOfProcessOcrService_SetActivePack_StopsRunningWorkerAndLazyRelaunchesOnNextRecognize()
    {
        using OutOfProcessOcrService service = new(new OutOfProcessOcrOptions
        {
            ActivePackId = "v6-tiny",
            RequestTimeout = TimeSpan.FromSeconds(5),
            StartupConnectTimeout = TimeSpan.FromSeconds(5),
            WorkerIdleTimeout = TimeSpan.FromSeconds(20),
            ExtraWorkerArguments = ["--test-mode=echo"],
            SkipPackCheckForTesting = true
        });

        OcrRecognitionResult first = await service.RecognizeAsync(CreateSampleImage(24, 16));
        Assert.Equal(OcrStatus.Success, first.Status);
        Assert.True(service.IsWorkerRunning);
        int firstPid = service.ActiveWorkerProcessId!.Value;
        Assert.Equal(1, service.WorkerLaunchCount);

        // 切换到相同包 ID 应返回 false 且保持现有 Worker 不重启
        Assert.False(service.SetActivePack("v6-tiny"));
        Assert.True(service.IsWorkerRunning);
        Assert.Equal(firstPid, service.ActiveWorkerProcessId);
        Assert.Equal(1, service.WorkerLaunchCount);

        // 切换到不同包 ID 应立即优雅停止旧 Worker（零预启动新 Worker）
        Assert.True(service.SetActivePack("v5-mobile"));
        Assert.Equal("v5-mobile", service.ActivePackId);
        Assert.False(service.IsWorkerRunning);
        Assert.Null(service.ActiveWorkerProcessId);
        Assert.True(await WaitForProcessExitAsync(firstPid, TimeSpan.FromSeconds(3)));
        Assert.Equal(1, service.WorkerLaunchCount);

        // 下次识别按新包 ID 懒拉起全新 Worker
        OcrRecognitionResult second = await service.RecognizeAsync(CreateSampleImage(32, 20));
        Assert.Equal(OcrStatus.Success, second.Status);
        Assert.Equal("echo:32x20", second.Lines[0].Text);
        Assert.True(service.IsWorkerRunning);
        Assert.Equal(2, service.WorkerLaunchCount);
        Assert.NotEqual(firstPid, service.ActiveWorkerProcessId);

        // 非法包 ID 必须抛 ArgumentException
        Assert.Throws<ArgumentException>(() => service.SetActivePack("../evil"));
    }

    private static OcrImageInput CreateSampleImage(int width, int height)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        Array.Fill(pixels, (byte)255);
        return new OcrImageInput(width, height, stride, pixels);
    }

    private static async Task<bool> WaitForProcessExitAsync(int pid, TimeSpan timeout)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            try
            {
                using Process proc = Process.GetProcessById(pid);
                if (proc.HasExited)
                {
                    return true;
                }
            }
            catch (ArgumentException)
            {
                return true;
            }
            catch (InvalidOperationException)
            {
                return true;
            }

            await Task.Delay(50).ConfigureAwait(false);
        }

        return false;
    }
}
