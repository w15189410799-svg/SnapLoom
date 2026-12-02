using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 基于本地 JSON 文件的原子配置持久化存储：
/// 1. 写入采用同目录临时文件 + Flush(true) + File.Move 原子替换，防止掉电或并发写导致配置截断；
/// 2. 读取时若文件损坏或 JSON 格式异常，自动备份损坏文件并安全回退至默认配置，绝不阻断应用启动；
/// 3. 加载与保存均自动执行字段归一化，防止非法热键/超时值/颜色字符串污染运行态。
/// </summary>
public sealed class JsonAppConfigStore : IAppConfigStore
{
    private static readonly JsonSerializerOptions SerializerOptions = CreateSerializerOptions();

    private readonly string _configFilePath;
    private readonly TimeProvider _timeProvider;
    private readonly object _syncRoot = new();

    public JsonAppConfigStore(string? configFilePath = null, TimeProvider? timeProvider = null)
    {
        string resolvedPath = string.IsNullOrWhiteSpace(configFilePath)
            ? GetDefaultConfigFilePath()
            : configFilePath;

        _configFilePath = Path.GetFullPath(resolvedPath);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string ConfigFilePath => _configFilePath;

    public static string GetDefaultConfigDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string baseRoot = string.IsNullOrWhiteSpace(localAppData) ? Path.GetTempPath() : localAppData;
        return Path.Combine(baseRoot, "ScreenshotApp");
    }

    public static string GetDefaultConfigFilePath()
    {
        return Path.Combine(GetDefaultConfigDirectory(), "config.json");
    }

    public AppConfigLoadResult Load()
    {
        lock (_syncRoot)
        {
            if (!File.Exists(_configFilePath))
            {
                return new AppConfigLoadResult(
                    AppConfig.CreateDefault(),
                    LoadedFromDisk: false,
                    RecoveredFromCorruption: false,
                    WarningMessage: null);
            }

            try
            {
                string json = File.ReadAllText(_configFilePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    TryQuarantineCorruptFile();
                    return new AppConfigLoadResult(
                        AppConfig.CreateDefault(),
                        LoadedFromDisk: false,
                        RecoveredFromCorruption: true,
                        WarningMessage: "配置文件为空，已恢复默认设置。");
                }

                AppConfig? parsed = JsonSerializer.Deserialize<AppConfig>(json, SerializerOptions);
                if (parsed is null)
                {
                    TryQuarantineCorruptFile();
                    return new AppConfigLoadResult(
                        AppConfig.CreateDefault(),
                        LoadedFromDisk: false,
                        RecoveredFromCorruption: true,
                        WarningMessage: "配置内容无效，已恢复默认设置。");
                }

                return new AppConfigLoadResult(
                    parsed.Normalize(),
                    LoadedFromDisk: true,
                    RecoveredFromCorruption: false,
                    WarningMessage: null);
            }
            catch (JsonException ex)
            {
                TryQuarantineCorruptFile();
                return new AppConfigLoadResult(
                    AppConfig.CreateDefault(),
                    LoadedFromDisk: false,
                    RecoveredFromCorruption: true,
                    WarningMessage: $"配置文件格式损坏，已备份原文件并恢复默认设置（{ex.Message}）。");
            }
            catch (IOException ex)
            {
                return new AppConfigLoadResult(
                    AppConfig.CreateDefault(),
                    LoadedFromDisk: false,
                    RecoveredFromCorruption: true,
                    WarningMessage: $"无法读取配置文件，已临时使用默认设置（{ex.Message}）。");
            }
            catch (UnauthorizedAccessException ex)
            {
                return new AppConfigLoadResult(
                    AppConfig.CreateDefault(),
                    LoadedFromDisk: false,
                    RecoveredFromCorruption: true,
                    WarningMessage: $"没有配置文件读取权限，已临时使用默认设置（{ex.Message}）。");
            }
        }
    }

    public void Save(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        AppConfig normalized = config.Normalize();
        string json = JsonSerializer.Serialize(normalized, SerializerOptions);

        lock (_syncRoot)
        {
            string? directory = Path.GetDirectoryName(_configFilePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string fileName = Path.GetFileName(_configFilePath);
            string tempDir = string.IsNullOrWhiteSpace(directory) ? "." : directory;
            string tempPath = Path.Combine(tempDir, $"{fileName}.{Guid.NewGuid():N}.tmp");

            try
            {
                using (FileStream stream = new(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (StreamWriter writer = new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
                {
                    writer.Write(json);
                    writer.WriteLine();
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }

                File.Move(tempPath, _configFilePath, overwrite: true);
            }
            catch
            {
                TryDeleteQuietly(tempPath);
                throw;
            }
        }
    }

    public bool TrySave(AppConfig config, out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(config);

        try
        {
            Save(config);
            errorMessage = null;
            return true;
        }
        catch (IOException ex)
        {
            errorMessage = ex.Message;
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private void TryQuarantineCorruptFile()
    {
        try
        {
            if (!File.Exists(_configFilePath))
            {
                return;
            }

            string timestamp = _timeProvider.GetUtcNow().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string backupPath = $"{_configFilePath}.corrupt.{timestamp}.bak";
            File.Move(_configFilePath, backupPath, overwrite: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        JsonSerializerOptions options = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
