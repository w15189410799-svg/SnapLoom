using System.Security;
using Microsoft.Win32;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Startup;

/// <summary>
/// 基于当前用户注册表（HKCU\Software\Microsoft\Windows\CurrentVersion\Run）的开机自启服务：
/// - 无需 UAC 管理员权限；
/// - 实时读取注册表作为单一事实来源，自动识别便携版移动目录后的旧路径；
/// - 拒绝将 dotnet.exe 宿主误注册为开机自启项。
/// </summary>
public sealed class Win32StartupService : IStartupService
{
    public const string DefaultRunRegistrySubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string DefaultValueName = "ScreenshotApp";

    private readonly string _registrySubKeyPath;
    private readonly string _valueName;
    private readonly string? _normalizedExecutablePath;
    private readonly bool _requireExecutableExists;

    public Win32StartupService(string valueName = DefaultValueName, string? executablePath = null)
        : this(
            DefaultRunRegistrySubKeyPath,
            valueName,
            executablePath ?? Environment.ProcessPath,
            requireExecutableExists: true)
    {
    }

    internal Win32StartupService(
        string registrySubKeyPath,
        string valueName,
        string? executablePath,
        bool requireExecutableExists = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registrySubKeyPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(valueName);

        _registrySubKeyPath = registrySubKeyPath;
        _valueName = valueName;
        _requireExecutableExists = requireExecutableExists;
        _normalizedExecutablePath = TryNormalizeExecutablePath(executablePath, out string normalized)
            ? normalized
            : null;
    }

    public bool IsSupported =>
        _normalizedExecutablePath is not null &&
        (!_requireExecutableExists || File.Exists(_normalizedExecutablePath));

    internal string? ExecutablePath => _normalizedExecutablePath;

    public StartupRegistrationStatus GetStatus()
    {
        try
        {
            using RegistryKey? runKey = Registry.CurrentUser.OpenSubKey(_registrySubKeyPath, writable: false);
            if (runKey is null)
            {
                return StartupRegistrationStatus.Disabled;
            }

            string? rawCommand = runKey.GetValue(_valueName) as string;
            if (string.IsNullOrWhiteSpace(rawCommand))
            {
                return StartupRegistrationStatus.Disabled;
            }

            string? registeredPath = ExtractExecutablePath(rawCommand);
            if (string.IsNullOrWhiteSpace(registeredPath) || _normalizedExecutablePath is null)
            {
                return StartupRegistrationStatus.EnabledForDifferentExecutable;
            }

            if (!TryGetNormalizedPath(registeredPath, out string normalizedRegistered))
            {
                return StartupRegistrationStatus.EnabledForDifferentExecutable;
            }

            return string.Equals(normalizedRegistered, _normalizedExecutablePath, StringComparison.OrdinalIgnoreCase)
                ? StartupRegistrationStatus.EnabledForCurrentExecutable
                : StartupRegistrationStatus.EnabledForDifferentExecutable;
        }
        catch (SecurityException)
        {
            return StartupRegistrationStatus.Disabled;
        }
        catch (UnauthorizedAccessException)
        {
            return StartupRegistrationStatus.Disabled;
        }
        catch (IOException)
        {
            return StartupRegistrationStatus.Disabled;
        }
    }

    public bool IsEnabled()
    {
        return GetStatus() == StartupRegistrationStatus.EnabledForCurrentExecutable;
    }

    public bool TrySetEnabled(bool enabled, out string? errorMessage)
    {
        if (enabled && !IsSupported)
        {
            errorMessage = "当前运行宿主不是独立可执行文件，无法注册开机自启。";
            return false;
        }

        try
        {
            if (enabled)
            {
                using RegistryKey? runKey = Registry.CurrentUser.CreateSubKey(_registrySubKeyPath, writable: true);
                if (runKey is null)
                {
                    errorMessage = "无法打开当前用户的开机自启注册表项。";
                    return false;
                }

                runKey.SetValue(_valueName, FormatCommandLine(_normalizedExecutablePath!), RegistryValueKind.String);
            }
            else
            {
                using RegistryKey? runKey = Registry.CurrentUser.OpenSubKey(_registrySubKeyPath, writable: true);
                runKey?.DeleteValue(_valueName, throwOnMissingValue: false);
            }

            errorMessage = null;
            return true;
        }
        catch (UnauthorizedAccessException ex)
        {
            errorMessage = ex.Message;
            return false;
        }
        catch (SecurityException ex)
        {
            errorMessage = ex.Message;
            return false;
        }
        catch (IOException ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    internal static string FormatCommandLine(string fullExecutablePath)
    {
        return $"\"{fullExecutablePath}\"";
    }

    internal static string? ExtractExecutablePath(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        string trimmed = commandLine.Trim();
        if (trimmed[0] == '"')
        {
            int closingQuote = trimmed.IndexOf('"', startIndex: 1);
            if (closingQuote <= 1)
            {
                return null;
            }

            return trimmed[1..closingQuote].Trim();
        }

        int exeIndex = 0;
        while (exeIndex < trimmed.Length)
        {
            int match = trimmed.IndexOf(".exe", exeIndex, StringComparison.OrdinalIgnoreCase);
            if (match < 0)
            {
                break;
            }

            int afterExe = match + 4;
            if (afterExe == trimmed.Length || char.IsWhiteSpace(trimmed[afterExe]))
            {
                return trimmed[..afterExe].Trim();
            }

            exeIndex = afterExe;
        }

        int firstSpace = trimmed.IndexOf(' ');
        return firstSpace > 0 ? trimmed[..firstSpace] : trimmed;
    }

    internal static bool TryNormalizeExecutablePath(string? executablePath, out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        if (!TryGetNormalizedPath(executablePath.Trim(), out string fullPath))
        {
            return false;
        }

        if (!fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string fileName = Path.GetFileName(fullPath);
        if (string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        normalizedPath = fullPath;
        return true;
    }

    private static bool TryGetNormalizedPath(string rawPath, out string fullPath)
    {
        fullPath = string.Empty;
        try
        {
            fullPath = Path.GetFullPath(rawPath);
            return !string.IsNullOrWhiteSpace(fullPath);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
        catch (PathTooLongException)
        {
            return false;
        }
    }
}
