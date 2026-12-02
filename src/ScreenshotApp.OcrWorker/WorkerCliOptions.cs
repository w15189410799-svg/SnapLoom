using System.Globalization;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.OcrWorker;

internal sealed record WorkerCliOptions(
    string PipeName,
    string? PackDirectory,
    TimeSpan IdleTimeout,
    string Mode,
    int TestDelayMilliseconds,
    string? RuntimeDirectory = null,
    OcrModelPreset ModelPreset = OcrModelPreset.PPOCRv6Tiny,
    string DetModelFileName = WorkerCliOptions.DefaultV6TinyDetFileName,
    string RecModelFileName = WorkerCliOptions.DefaultV6TinyRecFileName,
    string DictFileName = WorkerCliOptions.DefaultV6TinyDictFileName,
    string ClsModelFileName = WorkerCliOptions.DefaultClsFileName)
{
    public const double DefaultIdleSeconds = 45.0;
    public const string OnnxMode = "onnx";
    public const string TestEchoMode = "echo";
    public const string TestDelayMode = "delay";
    public const string TestCrashMode = "crash";

    public const string DefaultV6TinyDetFileName = "PP-OCRv6_det_tiny.onnx";
    public const string DefaultV6TinyRecFileName = "PP-OCRv6_rec_tiny.onnx";
    public const string DefaultV6TinyDictFileName = "ppocrv6_tiny_dict.txt";

    public const string DefaultV5DetFileName = "ch_PP-OCRv5_det_mobile.onnx";
    public const string DefaultV5RecFileName = "ch_PP-OCRv5_rec_mobile.onnx";
    public const string DefaultV5DictFileName = "ppocrv5_dict.txt";

    public const string DefaultClsFileName = "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx";

    public bool IsOnnxMode => Mode.Equals(OnnxMode, StringComparison.OrdinalIgnoreCase);

    public string? EffectiveRuntimeDirectory =>
        string.IsNullOrWhiteSpace(RuntimeDirectory) ? PackDirectory : RuntimeDirectory;

    public static bool TryParse(string[] args, out WorkerCliOptions? options, out string? error)
    {
        options = null;
        error = null;

        string? pipeName = null;
        string? packDir = null;
        string? runtimeDir = null;
        double idleSeconds = DefaultIdleSeconds;
        string mode = OnnxMode;
        int testDelayMs = 0;
        OcrModelPreset preset = OcrModelPreset.PPOCRv6Tiny;
        string? detFile = null;
        string? recFile = null;
        string? dictFile = null;
        string? clsFile = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (TryReadValue(args, ref i, arg, "--pipe", out string? pipeValue))
            {
                pipeName = pipeValue;
            }
            else if (TryReadValue(args, ref i, arg, "--pack-dir", out string? packValue))
            {
                packDir = packValue;
            }
            else if (TryReadValue(args, ref i, arg, "--runtime-dir", out string? runtimeValue))
            {
                runtimeDir = runtimeValue;
            }
            else if (TryReadValue(args, ref i, arg, "--preset", out string? presetValue))
            {
                if (!TryParsePreset(presetValue, out preset))
                {
                    error = $"Unsupported --preset value: '{presetValue}'. Expected PPOCRv6Tiny or PPOCRv5.";
                    return false;
                }
            }
            else if (TryReadValue(args, ref i, arg, "--det", out string? detValue))
            {
                if (!TryValidateSafeFileOption("--det", detValue, out detFile, out error))
                {
                    return false;
                }
            }
            else if (TryReadValue(args, ref i, arg, "--rec", out string? recValue))
            {
                if (!TryValidateSafeFileOption("--rec", recValue, out recFile, out error))
                {
                    return false;
                }
            }
            else if (TryReadValue(args, ref i, arg, "--dict", out string? dictValue))
            {
                if (!TryValidateSafeFileOption("--dict", dictValue, out dictFile, out error))
                {
                    return false;
                }
            }
            else if (TryReadValue(args, ref i, arg, "--cls", out string? clsValue))
            {
                if (!TryValidateSafeFileOption("--cls", clsValue, out clsFile, out error))
                {
                    return false;
                }
            }
            else if (TryReadValue(args, ref i, arg, "--idle-seconds", out string? idleValue))
            {
                if (!double.TryParse(idleValue, NumberStyles.Float, CultureInfo.InvariantCulture, out idleSeconds) ||
                    double.IsNaN(idleSeconds) ||
                    double.IsInfinity(idleSeconds) ||
                    idleSeconds <= 0.0 ||
                    idleSeconds > 3600.0)
                {
                    error = $"Invalid --idle-seconds value: '{idleValue}'.";
                    return false;
                }
            }
            else if (TryReadValue(args, ref i, arg, "--test-mode", out string? modeValue))
            {
                if (!TryParseTestMode(modeValue, out mode, out testDelayMs, out error))
                {
                    return false;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(pipeName))
        {
            error = "Missing required argument: --pipe=<unique-name>.";
            return false;
        }

        if (mode.Equals(OnnxMode, StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(packDir))
        {
            error = "Missing required argument: --pack-dir=<dir>.";
            return false;
        }

        string effectiveDet = detFile ?? (preset == OcrModelPreset.PPOCRv5 ? DefaultV5DetFileName : DefaultV6TinyDetFileName);
        string effectiveRec = recFile ?? (preset == OcrModelPreset.PPOCRv5 ? DefaultV5RecFileName : DefaultV6TinyRecFileName);
        string effectiveDict = dictFile ?? (preset == OcrModelPreset.PPOCRv5 ? DefaultV5DictFileName : DefaultV6TinyDictFileName);
        string effectiveCls = clsFile ?? DefaultClsFileName;

        options = new WorkerCliOptions(
            PipeName: pipeName.Trim(),
            PackDirectory: string.IsNullOrWhiteSpace(packDir) ? null : packDir.Trim(),
            IdleTimeout: TimeSpan.FromSeconds(idleSeconds),
            Mode: mode,
            TestDelayMilliseconds: testDelayMs,
            RuntimeDirectory: string.IsNullOrWhiteSpace(runtimeDir) ? null : runtimeDir.Trim(),
            ModelPreset: preset,
            DetModelFileName: effectiveDet,
            RecModelFileName: effectiveRec,
            DictFileName: effectiveDict,
            ClsModelFileName: effectiveCls);
        return true;
    }

    private static bool TryParsePreset(string? raw, out OcrModelPreset preset)
    {
        preset = OcrModelPreset.PPOCRv6Tiny;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        if (trimmed.Equals(nameof(OcrModelPreset.PPOCRv6Tiny), StringComparison.OrdinalIgnoreCase))
        {
            preset = OcrModelPreset.PPOCRv6Tiny;
            return true;
        }

        if (trimmed.Equals(nameof(OcrModelPreset.PPOCRv5), StringComparison.OrdinalIgnoreCase))
        {
            preset = OcrModelPreset.PPOCRv5;
            return true;
        }

        return false;
    }

    private static bool TryValidateSafeFileOption(string optionName, string? raw, out string? fileName, out string? error)
    {
        fileName = null;
        error = null;
        if (!OcrPackIdRules.IsSafeFileName(raw))
        {
            error = $"Invalid {optionName} file name: '{raw}'.";
            return false;
        }

        fileName = raw;
        return true;
    }

    private static bool TryReadValue(string[] args, ref int index, string arg, string optionName, out string? value)
    {
        string prefix = optionName + "=";
        if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = arg.Substring(prefix.Length);
            return true;
        }

        if (arg.Equals(optionName, StringComparison.OrdinalIgnoreCase) && index + 1 < args.Length)
        {
            index++;
            value = args[index];
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryParseTestMode(
        string? rawMode,
        out string mode,
        out int delayMs,
        out string? error)
    {
        mode = OnnxMode;
        delayMs = 0;
        error = null;

        if (string.IsNullOrWhiteSpace(rawMode))
        {
            error = "Empty --test-mode value.";
            return false;
        }

        string trimmed = rawMode.Trim();
        if (trimmed.Equals(TestEchoMode, StringComparison.OrdinalIgnoreCase))
        {
            mode = TestEchoMode;
            return true;
        }

        if (trimmed.Equals(TestCrashMode, StringComparison.OrdinalIgnoreCase))
        {
            mode = TestCrashMode;
            return true;
        }

        const string delayPrefix = "delay-ms:";
        if (trimmed.StartsWith(delayPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string delayText = trimmed.Substring(delayPrefix.Length);
            if (int.TryParse(delayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
                parsed >= 0 &&
                parsed <= 60_000)
            {
                mode = TestDelayMode;
                delayMs = parsed;
                return true;
            }

            error = $"Invalid --test-mode delay duration: '{trimmed}'.";
            return false;
        }

        error = $"Unsupported --test-mode value: '{trimmed}'.";
        return false;
    }
}
