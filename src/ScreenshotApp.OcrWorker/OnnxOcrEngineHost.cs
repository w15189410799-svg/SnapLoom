using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using RapidOcrNet;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using SkiaSharp;

namespace ScreenshotApp.OcrWorker;

/// <summary>
/// 独立子进程内的 ONNX / RapidOcrNet 推理宿主：
/// - 启动最早阶段通过 NativeLibrary.SetDllImportResolver 从共享 runtime\ 目录（或回退 pack 目录）加载 onnxruntime.dll；
/// - 严格区分模型家族预设：
///   * PPOCRv6Tiny -> RapidOcrModelSet.PPOCRv6Tiny + Padding=50, ImgResize=1024；
///   * PPOCRv5     -> RapidOcrModelSet.PPOCRv5Latin (ImageNet 归一化) + Padding=24, ImgResize=960；
/// - 全预设锁定 EnableCpuMemArena=false、EnableMemoryPattern=false、DoAngle=false，保持退出后主进程 ΔPriv=0.00 MB。
/// </summary>
internal sealed class OnnxOcrEngineHost : IDisposable
{
    public const string OnnxRuntimeFileName = "onnxruntime.dll";
    public const string DetModelFileName = WorkerCliOptions.DefaultV6TinyDetFileName;
    public const string RecModelFileName = WorkerCliOptions.DefaultV6TinyRecFileName;
    public const string DictFileName = WorkerCliOptions.DefaultV6TinyDictFileName;
    public const string ClsModelFileName = WorkerCliOptions.DefaultClsFileName;

    private static readonly RapidOcrOptions V6TinyInferenceOptions = RapidOcrOptions.Default with
    {
        Padding = 50,
        ImgResize = 1024,
        DoAngle = false,
        MostAngle = false,
        ReturnWordBox = true,
        ReturnSingleCharBox = false
    };

    private static readonly RapidOcrOptions V5InferenceOptions = RapidOcrOptions.Default with
    {
        Padding = 24,
        ImgResize = 960,
        DoAngle = false,
        MostAngle = false,
        ReturnWordBox = true,
        ReturnSingleCharBox = false
    };

    private static int _resolverRegistered;
    private static string? _resolvedOnnxRuntimePath;

    private readonly string _runtimeDirectory;
    private readonly string _packDirectory;
    private readonly OcrModelPreset _modelPreset;
    private readonly string _detModelFileName;
    private readonly string _recModelFileName;
    private readonly string _dictFileName;
    private readonly string _clsModelFileName;
    private readonly RapidOcrOptions _inferenceOptions;
    private RapidOcr? _ocr;
    private bool _disposed;

    public OnnxOcrEngineHost(string packDirectory)
        : this(
            runtimeDirectory: packDirectory,
            packDirectory: packDirectory,
            modelPreset: OcrModelPreset.PPOCRv6Tiny,
            detModelFileName: DetModelFileName,
            recModelFileName: RecModelFileName,
            dictFileName: DictFileName,
            clsModelFileName: ClsModelFileName)
    {
    }

    public OnnxOcrEngineHost(WorkerCliOptions options)
        : this(
            runtimeDirectory: options.EffectiveRuntimeDirectory ?? throw new ArgumentException("Runtime directory must not be empty.", nameof(options)),
            packDirectory: options.PackDirectory ?? throw new ArgumentException("Pack directory must not be empty.", nameof(options)),
            modelPreset: options.ModelPreset,
            detModelFileName: options.DetModelFileName,
            recModelFileName: options.RecModelFileName,
            dictFileName: options.DictFileName,
            clsModelFileName: options.ClsModelFileName)
    {
    }

    public OnnxOcrEngineHost(
        string runtimeDirectory,
        string packDirectory,
        OcrModelPreset modelPreset,
        string detModelFileName,
        string recModelFileName,
        string dictFileName,
        string clsModelFileName)
    {
        if (string.IsNullOrWhiteSpace(runtimeDirectory))
        {
            throw new ArgumentException("Runtime directory must not be empty.", nameof(runtimeDirectory));
        }

        if (string.IsNullOrWhiteSpace(packDirectory))
        {
            throw new ArgumentException("Pack directory must not be empty.", nameof(packDirectory));
        }

        _runtimeDirectory = runtimeDirectory;
        _packDirectory = packDirectory;
        _modelPreset = modelPreset;
        _detModelFileName = detModelFileName;
        _recModelFileName = recModelFileName;
        _dictFileName = dictFileName;
        _clsModelFileName = clsModelFileName;
        _inferenceOptions = CreateInferenceOptions(modelPreset);
    }

    public bool IsInitialized => _ocr is not null;

    /// <summary>
    /// 在进程启动最早阶段注册 onnxruntime 原生库解析器，仅允许从共享 runtime\（或回退 pack）目录加载，
    /// 避免回退到系统目录中的旧版本 onnxruntime.dll。
    /// </summary>
    public static void RegisterNativeResolver(string runtimeDirectory)
    {
        if (string.IsNullOrWhiteSpace(runtimeDirectory))
        {
            throw new ArgumentException("Runtime directory must not be empty.", nameof(runtimeDirectory));
        }

        _resolvedOnnxRuntimePath = Path.Combine(runtimeDirectory, OnnxRuntimeFileName);

        if (Interlocked.Exchange(ref _resolverRegistered, 1) != 0)
        {
            return;
        }

        Assembly ortAssembly = typeof(InferenceSession).Assembly;
        NativeLibrary.SetDllImportResolver(ortAssembly, ResolveOnnxRuntimeLibrary);
    }

    internal static RapidOcrOptions CreateInferenceOptions(OcrModelPreset preset)
    {
        return preset switch
        {
            OcrModelPreset.PPOCRv5 => V5InferenceOptions,
            OcrModelPreset.PPOCRv6Tiny => V6TinyInferenceOptions,
            _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "Unsupported OCR model preset.")
        };
    }

    internal static RapidOcrModelSet CreateModelSet(
        OcrModelPreset preset,
        string detPath,
        string clsPath,
        string recPath,
        string keysPath)
    {
        RapidOcrModelSet baseSet = preset switch
        {
            OcrModelPreset.PPOCRv5 => RapidOcrModelSet.PPOCRv5Latin,
            OcrModelPreset.PPOCRv6Tiny => RapidOcrModelSet.PPOCRv6Tiny,
            _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "Unsupported OCR model preset.")
        };

        return baseSet with
        {
            DetModelPath = detPath,
            ClsModelPath = clsPath,
            RecModelPath = recPath,
            KeysPath = keysPath
        };
    }

    public OcrWorkerResponseDto Recognize(OcrWorkerImageFrame image, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(image);
        cancellationToken.ThrowIfCancellationRequested();

        RapidOcr ocr = EnsureInitialized();

        SKImageInfo imageInfo = new(
            image.Width,
            image.Height,
            SKColorType.Bgra8888,
            SKAlphaType.Unpremul);

        GCHandle pinnedPixels = GCHandle.Alloc(image.BgraPixels, GCHandleType.Pinned);
        try
        {
            using SKBitmap bitmap = new();
            if (!bitmap.InstallPixels(imageInfo, pinnedPixels.AddrOfPinnedObject(), image.Stride))
            {
                throw new InvalidOperationException("Failed to install BGRA pixel buffer into SKBitmap.");
            }

            OcrResult rawResult = ocr.Detect(bitmap, _inferenceOptions, cancellationToken);
            OcrWorkerResponseDto mapped = OcrResultPolygonMapper.MapOcrResult(rawResult, image.Width, image.Height);
            return EmDashGapRestorer.Restore(mapped, image);
        }
        finally
        {
            pinnedPixels.Free();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _ocr?.Dispose();
        _ocr = null;
    }

    private RapidOcr EnsureInitialized()
    {
        if (_ocr is not null)
        {
            return _ocr;
        }

        string onnxRuntimePath = Path.Combine(_runtimeDirectory, OnnxRuntimeFileName);
        string detPath = Path.Combine(_packDirectory, _detModelFileName);
        string recPath = Path.Combine(_packDirectory, _recModelFileName);
        string keysPath = Path.Combine(_packDirectory, _dictFileName);
        string clsPath = ResolveClsModelPath();

        EnsureFileExists(onnxRuntimePath);
        EnsureFileExists(detPath);
        EnsureFileExists(recPath);
        EnsureFileExists(keysPath);
        EnsureFileExists(clsPath);

        int threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
        using SessionOptions sessionOptions = RapidOcr.GetDefaultSessionOptions(threads);
        sessionOptions.EnableCpuMemArena = false;
        sessionOptions.EnableMemoryPattern = false;

        RapidOcrModelSet modelSet = CreateModelSet(_modelPreset, detPath, clsPath, recPath, keysPath);

        RapidOcr ocr = new();
        try
        {
            ocr.InitModels(modelSet, sessionOptions);
            _ocr = ocr;
            return _ocr;
        }
        catch
        {
            ocr.Dispose();
            throw;
        }
    }

    private string ResolveClsModelPath()
    {
        string inRuntime = Path.Combine(_runtimeDirectory, _clsModelFileName);
        if (File.Exists(inRuntime))
        {
            return inRuntime;
        }

        string inPack = Path.Combine(_packDirectory, _clsModelFileName);
        return File.Exists(inPack) ? inPack : inRuntime;
    }

    private static nint ResolveOnnxRuntimeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!libraryName.Equals("onnxruntime", StringComparison.OrdinalIgnoreCase) &&
            !libraryName.Equals(OnnxRuntimeFileName, StringComparison.OrdinalIgnoreCase))
        {
            return nint.Zero;
        }

        string? targetPath = _resolvedOnnxRuntimePath;
        if (string.IsNullOrWhiteSpace(targetPath) || !File.Exists(targetPath))
        {
            throw new FileNotFoundException(
                $"Required ONNX Runtime native library not found in OCR pack directory: '{targetPath ?? "(unset)"}'.",
                targetPath);
        }

        return NativeLibrary.Load(targetPath);
    }

    private static void EnsureFileExists(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Missing required OCR pack file: '{path}'.", path);
        }
    }
}
