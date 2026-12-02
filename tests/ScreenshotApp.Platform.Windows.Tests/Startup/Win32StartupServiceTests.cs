using Microsoft.Win32;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Startup;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Startup;

public sealed class Win32StartupServiceTests
{
    [Fact]
    public void EnableDisableAndStatus_WorksAgainstIsolatedRegistrySubKey()
    {
        string testSubKey = $@"Software\ScreenshotApp_UnitTests\{Guid.NewGuid():N}";
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenshotApp Startup Test " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string exePath = Path.Combine(tempDir, "ScreenshotApp.App.Windows.exe");
        File.WriteAllBytes(exePath, [0x4D, 0x5A]);

        try
        {
            Win32StartupService service = new(testSubKey, "ScreenshotAppTest", exePath, requireExecutableExists: true);
            Assert.True(service.IsSupported);
            Assert.Equal(StartupRegistrationStatus.Disabled, service.GetStatus());
            Assert.False(service.IsEnabled());

            Assert.True(service.TrySetEnabled(true, out string? enableError));
            Assert.Null(enableError);
            Assert.Equal(StartupRegistrationStatus.EnabledForCurrentExecutable, service.GetStatus());
            Assert.True(service.IsEnabled());

            // 校验带空格路径已被双引号正确包裹写入 HKCU
            using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(testSubKey, writable: false))
            {
                Assert.NotNull(key);
                string? rawValue = key.GetValue("ScreenshotAppTest") as string;
                Assert.Equal($"\"{Path.GetFullPath(exePath)}\"", rawValue);
            }

            Assert.True(service.TrySetEnabled(false, out string? disableError));
            Assert.Null(disableError);
            Assert.Equal(StartupRegistrationStatus.Disabled, service.GetStatus());
            Assert.False(service.IsEnabled());
        }
        finally
        {
            TryDeleteRegistrySubKey(testSubKey);
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void GetStatus_DetectsDifferentPortablePath_AndUpdatesCleanlyOnEnable()
    {
        string testSubKey = $@"Software\ScreenshotApp_UnitTests\{Guid.NewGuid():N}";
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenshotApp_MoveTest_" + Guid.NewGuid().ToString("N"));
        string oldDir = Path.Combine(tempDir, "OldFolder");
        string newDir = Path.Combine(tempDir, "NewFolder");
        Directory.CreateDirectory(oldDir);
        Directory.CreateDirectory(newDir);

        string oldExe = Path.Combine(oldDir, "ScreenshotApp.App.Windows.exe");
        string newExe = Path.Combine(newDir, "ScreenshotApp.App.Windows.exe");
        File.WriteAllBytes(oldExe, [0x4D, 0x5A]);
        File.WriteAllBytes(newExe, [0x4D, 0x5A]);

        try
        {
            Win32StartupService oldService = new(testSubKey, "ScreenshotAppTest", oldExe, requireExecutableExists: true);
            Assert.True(oldService.TrySetEnabled(true, out _));

            Win32StartupService newService = new(testSubKey, "ScreenshotAppTest", newExe, requireExecutableExists: true);
            Assert.Equal(StartupRegistrationStatus.EnabledForDifferentExecutable, newService.GetStatus());
            Assert.False(newService.IsEnabled());

            // 重新开启后应自动覆盖为当前可执行文件路径
            Assert.True(newService.TrySetEnabled(true, out string? error));
            Assert.Null(error);
            Assert.Equal(StartupRegistrationStatus.EnabledForCurrentExecutable, newService.GetStatus());
            Assert.True(newService.IsEnabled());
        }
        finally
        {
            TryDeleteRegistrySubKey(testSubKey);
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void IsSupported_RejectsDotnetHostDllAndMissingExecutable()
    {
        string testSubKey = $@"Software\ScreenshotApp_UnitTests\{Guid.NewGuid():N}";

        Win32StartupService dotnetHost = new(testSubKey, "ScreenshotAppTest", @"C:\Program Files\dotnet\dotnet.exe", requireExecutableExists: false);
        Assert.False(dotnetHost.IsSupported);
        Assert.False(dotnetHost.TrySetEnabled(true, out string? dotnetError));
        Assert.False(string.IsNullOrWhiteSpace(dotnetError));

        Win32StartupService dllHost = new(testSubKey, "ScreenshotAppTest", @"D:\app\ScreenshotApp.App.Windows.dll", requireExecutableExists: false);
        Assert.False(dllHost.IsSupported);

        Win32StartupService missingExe = new(testSubKey, "ScreenshotAppTest", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".exe"), requireExecutableExists: true);
        Assert.False(missingExe.IsSupported);
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\ScreenshotApp\\ScreenshotApp.exe\"", @"C:\Program Files\ScreenshotApp\ScreenshotApp.exe")]
    [InlineData("\"C:\\My Tools\\ScreenshotApp.exe\" --minimized", @"C:\My Tools\ScreenshotApp.exe")]
    [InlineData(@"C:\My Tools\ScreenshotApp.exe --minimized", @"C:\My Tools\ScreenshotApp.exe")]
    [InlineData(@"D:\Tools\ScreenshotApp.exe", @"D:\Tools\ScreenshotApp.exe")]
    [InlineData("   ", null)]
    public void ExtractExecutablePath_ParsesQuotedAndUnquotedCommandLines(string? commandLine, string? expected)
    {
        Assert.Equal(expected, Win32StartupService.ExtractExecutablePath(commandLine));
    }

    private static void TryDeleteRegistrySubKey(string subKey)
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup race.
        }
    }
}
