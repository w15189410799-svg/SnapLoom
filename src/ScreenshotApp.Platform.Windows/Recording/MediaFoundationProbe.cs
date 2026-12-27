using System.Diagnostics;
using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Windows.Diagnostics;

namespace ScreenshotApp.Platform.Windows.Recording;

/// <summary>
/// MediaFoundation H.264 / AAC 环境探测结果（用于 Windows N/KN 检测与设置中心状态徽章）。
/// </summary>
public sealed record MediaFoundationProbeResult(
    bool IsMp4Available,
    bool HasHardwareH264Encoder,
    bool HasSoftwareH264Encoder,
    bool MissingMediaFeaturePack,
    string DiagnosticSummary,
    bool IsAacAvailable = false);

/// <summary>
/// 无异常 MediaFoundation 可用性探测服务：
/// 按序验证 mfplat.dll / mfreadwrite.dll → MFStartup → MFTEnumEx(H.264 硬件与软件编码器)，
/// 并在返回前释放全部临时 COM/MF 状态，确保 <see cref="MediaResourceTracker"/> 严格归零。
/// </summary>
public static unsafe class MediaFoundationProbe
{
    private const string MfPlatDll = "mfplat.dll";
    private const string MfReadWriteDll = "mfreadwrite.dll";
    private static readonly object ProbeLock = new();

    public static MediaFoundationProbeResult Probe()
    {
        lock (ProbeLock)
        {
            return ProbeLocked();
        }
    }

    private static MediaFoundationProbeResult ProbeLocked()
    {
        nint mfPlatHandle = nint.Zero;
        nint mfReadWriteHandle = nint.Zero;
        bool mfStarted = false;
        int mfNetBalance = 0;

        try
        {
            if (!NativeLibrary.TryLoad(MfPlatDll, out mfPlatHandle))
            {
                return CreateMissingPackResult("未检测到 mfplat.dll，当前系统可能缺少 Windows Media Feature Pack（Windows N/KN），建议安装后重试或改用 GIF 录制。");
            }

            if (!NativeLibrary.TryLoad(MfReadWriteDll, out mfReadWriteHandle))
            {
                return CreateMissingPackResult("未检测到 mfreadwrite.dll，当前系统可能缺少 Windows Media Feature Pack（Windows N/KN），建议安装后重试或改用 GIF 录制。");
            }

            int startupHr = MediaFoundationInterop.MFStartup(
                MediaFoundationInterop.MfVersion,
                MediaFoundationInterop.MfStartupNoSocket);

            if (startupHr < 0)
            {
                bool missingPack = startupHr is ComInteropHelper.HResultModNotFound or ComInteropHelper.HResultNotImplemented;
                string summary = missingPack
                    ? $"Media Foundation 初始化失败（0x{startupHr:X8}），当前系统可能缺少 Windows Media Feature Pack。"
                    : $"Media Foundation 初始化失败（HRESULT=0x{startupHr:X8}）。";
                return new MediaFoundationProbeResult(
                    IsMp4Available: false,
                    HasHardwareH264Encoder: false,
                    HasSoftwareH264Encoder: false,
                    MissingMediaFeaturePack: missingPack,
                    DiagnosticSummary: summary);
            }

            mfStarted = true;
            MediaResourceTracker.OnMfObjectAcquired();
            mfNetBalance++;

            int hardwareCount = CountH264Encoders(
                MediaFoundationInterop.MftEnumFlagHardware | MediaFoundationInterop.MftEnumFlagSortAndFilter,
                ref mfNetBalance);
            int softwareCount = CountH264Encoders(
                MediaFoundationInterop.MftEnumFlagSyncMft
                | MediaFoundationInterop.MftEnumFlagAsyncMft
                | MediaFoundationInterop.MftEnumFlagSortAndFilter,
                ref mfNetBalance);
            int aacCount = CountAacEncoders(ref mfNetBalance);

            bool hasHardware = hardwareCount > 0;
            bool hasSoftware = softwareCount > 0;
            bool isMp4Available = hasHardware || hasSoftware;
            bool isAacAvailable = aacCount > 0;

            string diagnosticSummary = isMp4Available
                ? $"Media Foundation H.264 可用（硬件编码器: {hardwareCount}，软件编码器: {softwareCount}，AAC 编码器: {aacCount}）。"
                : $"系统已加载 Media Foundation，但未检测到可用的 H.264 视频编码器（AAC 编码器: {aacCount}），建议改用 GIF 录制。";

            return new MediaFoundationProbeResult(
                IsMp4Available: isMp4Available,
                HasHardwareH264Encoder: hasHardware,
                HasSoftwareH264Encoder: hasSoftware,
                MissingMediaFeaturePack: false,
                DiagnosticSummary: diagnosticSummary,
                IsAacAvailable: isAacAvailable);
        }
        catch (DllNotFoundException ex)
        {
            return CreateMissingPackResult($"缺少 Media Foundation 动态库（{ex.Message}），可能未安装 Windows Media Feature Pack。");
        }
        catch (EntryPointNotFoundException ex)
        {
            return CreateMissingPackResult($"Media Foundation 入口点不完整（{ex.Message}），可能未安装 Windows Media Feature Pack。");
        }
        catch (Exception ex)
        {
            return new MediaFoundationProbeResult(
                IsMp4Available: false,
                HasHardwareH264Encoder: false,
                HasSoftwareH264Encoder: false,
                MissingMediaFeaturePack: false,
                DiagnosticSummary: $"Media Foundation 环境探测异常：{ex.Message}");
        }
        finally
        {
            if (mfStarted)
            {
                _ = MediaFoundationInterop.MFShutdown();
                MediaResourceTracker.OnMfObjectReleased();
                mfNetBalance--;
            }

            if (mfReadWriteHandle != nint.Zero)
            {
                NativeLibrary.Free(mfReadWriteHandle);
            }

            if (mfPlatHandle != nint.Zero)
            {
                NativeLibrary.Free(mfPlatHandle);
            }

            Debug.Assert(
                mfNetBalance == 0,
                $"Expected MediaFoundationProbe.Probe() net MF object delta == 0, actual={mfNetBalance}.");
        }
    }

    private static int CountH264Encoders(uint enumFlags, ref int mfNetBalance)
    {
        return CountEncoders(
            MediaFoundationInterop.MftCategoryVideoEncoder,
            enumFlags,
            MediaFoundationInterop.MfMediaTypeVideo,
            MediaFoundationInterop.MfVideoFormatH264,
            ref mfNetBalance);
    }

    private static int CountAacEncoders(ref int mfNetBalance)
    {
        uint flags = MediaFoundationInterop.MftEnumFlagSyncMft
            | MediaFoundationInterop.MftEnumFlagAsyncMft
            | MediaFoundationInterop.MftEnumFlagLocalMft
            | MediaFoundationInterop.MftEnumFlagSortAndFilter;
        return CountEncoders(
            MediaFoundationInterop.MftCategoryAudioEncoder,
            flags,
            MediaFoundationInterop.MfMediaTypeAudio,
            MediaFoundationInterop.MfAudioFormatAac,
            ref mfNetBalance);
    }

    private static int CountEncoders(
        Guid category,
        uint enumFlags,
        Guid outputMajorType,
        Guid outputSubtype,
        ref int mfNetBalance)
    {
        MediaFoundationInterop.MftRegisterTypeInfo outputType = new()
        {
            MajorType = outputMajorType,
            Subtype = outputSubtype
        };

        nint* activates = null;
        uint count = 0;

        int hr = MediaFoundationInterop.MFTEnumEx(
            category,
            enumFlags,
            pInputType: null,
            pOutputType: &outputType,
            pppMftActivate: &activates,
            pcMftActivate: &count);

        try
        {
            if (activates is not null)
            {
                for (uint i = 0; i < count; i++)
                {
                    nint item = activates[i];
                    if (item != nint.Zero)
                    {
                        MediaResourceTracker.OnMfObjectAcquired();
                        mfNetBalance++;
                        try
                        {
                            ComInteropHelper.ReleaseMf(ref item);
                            mfNetBalance--;
                        }
                        finally
                        {
                            activates[i] = nint.Zero;
                        }
                    }
                }
            }

            return hr >= 0 ? (int)count : 0;
        }
        finally
        {
            if (activates is not null)
            {
                Marshal.FreeCoTaskMem((nint)activates);
            }
        }
    }

    private static MediaFoundationProbeResult CreateMissingPackResult(string summary)
    {
        return new MediaFoundationProbeResult(
            IsMp4Available: false,
            HasHardwareH264Encoder: false,
            HasSoftwareH264Encoder: false,
            MissingMediaFeaturePack: true,
            DiagnosticSummary: summary);
    }
}
