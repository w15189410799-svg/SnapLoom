namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 本地配置加载结果，区分首次使用默认配置、正常磁盘加载与损坏配置自动回退。
/// </summary>
public readonly record struct AppConfigLoadResult(
    AppConfig Config,
    bool LoadedFromDisk,
    bool RecoveredFromCorruption,
    string? WarningMessage);

/// <summary>
/// 应用配置持久化存储契约。
/// </summary>
public interface IAppConfigStore
{
    string ConfigFilePath { get; }

    AppConfigLoadResult Load();

    void Save(AppConfig config);

    bool TrySave(AppConfig config, out string? errorMessage);
}
