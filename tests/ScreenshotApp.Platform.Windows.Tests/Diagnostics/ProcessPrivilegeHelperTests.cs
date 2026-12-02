using System.Globalization;
using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Interop;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Diagnostics;

public sealed partial class ProcessPrivilegeHelperTests
{
    [LibraryImport("shell32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint LocalFree(nint hMem);

    [Fact]
    public void IsCurrentProcessElevated_ReturnsDeterministicBooleanWithoutThrowing()
    {
        bool first = ProcessPrivilegeHelper.IsCurrentProcessElevated();
        bool second = ProcessPrivilegeHelper.IsCurrentProcessElevated();
        Assert.Equal(first, second);
    }

    [Fact]
    public void IsSupportedExecutableForRestart_RejectsDotnetHostAndNonExeAndAcceptsStandaloneExe()
    {
        Assert.False(ProcessPrivilegeHelper.IsSupportedExecutableForRestart(null, requireFileExists: false));
        Assert.False(ProcessPrivilegeHelper.IsSupportedExecutableForRestart("   ", requireFileExists: false));
        Assert.False(ProcessPrivilegeHelper.IsSupportedExecutableForRestart(@"C:\Program Files\dotnet\dotnet.exe", requireFileExists: false));
        Assert.False(ProcessPrivilegeHelper.IsSupportedExecutableForRestart(@"D:\app\ScreenshotApp.dll", requireFileExists: false));
        Assert.True(ProcessPrivilegeHelper.IsSupportedExecutableForRestart(@"D:\app\ScreenshotApp.App.Windows.exe", requireFileExists: false));
    }

    [Fact]
    public void BuildElevatedRestartArguments_PreservesCliArgsQuotesSpacesAndDeduplicatesWaitFlag()
    {
        string defaultArgs = ProcessPrivilegeHelper.BuildElevatedRestartArguments(null);
        Assert.Equal(ProcessPrivilegeHelper.WaitForInstanceArgument, defaultArgs);
        Assert.True(ProcessPrivilegeHelper.HasWaitForInstanceArgument([defaultArgs]));

        string forwarded = ProcessPrivilegeHelper.BuildElevatedRestartArguments(["--idle-seconds=120", @"--dir=C:\My Captures"]);
        Assert.Equal("--idle-seconds=120 \"--dir=C:\\My Captures\" --wait-for-instance", forwarded);

        string deduplicated = ProcessPrivilegeHelper.BuildElevatedRestartArguments(["--WAIT-FOR-INSTANCE", "--idle-seconds=60"]);
        Assert.Equal("--WAIT-FOR-INSTANCE --idle-seconds=60", deduplicated);
        Assert.True(ProcessPrivilegeHelper.HasWaitForInstanceArgument(["--WAIT-FOR-INSTANCE"]));
        Assert.False(ProcessPrivilegeHelper.HasWaitForInstanceArgument(["--idle-seconds=60"]));
    }

    [Fact]
    public void BuildElevatedRestartArguments_EscapesTrailingBackslashesAndEmbeddedQuotesPerCommandLineToArgvW()
    {
        string[] originalArgs =
        [
            @"--dir=C:\My Captures\",
            @"--dir2=C:\My Captures\\",
            @"--tag=hello ""world"" \path\""end\"
        ];

        string serialized = ProcessPrivilegeHelper.BuildElevatedRestartArguments(originalArgs);
        string[] parsed = ParseWindowsCommandLine($"app.exe {serialized}");

        Assert.Equal(5, parsed.Length);
        Assert.Equal(originalArgs[0], parsed[1]);
        Assert.Equal(originalArgs[1], parsed[2]);
        Assert.Equal(originalArgs[2], parsed[3]);
        Assert.Equal(ProcessPrivilegeHelper.WaitForInstanceArgument, parsed[4]);
    }

    [Fact]
    public void BuildRestartCommandLine_IncludesQuotedExecutablePathAndDeduplicatedWaitFlag()
    {
        const string exePath = @"C:\Program Files\My App\ScreenshotApp.App.Windows.exe";
        string commandLine = ProcessPrivilegeHelper.BuildRestartCommandLine(
            exePath,
            ["--idle-seconds=90", @"--dir=D:\Shot Folder\", "--wait-for-instance"]);

        string[] parsed = ParseWindowsCommandLine(commandLine);
        Assert.Equal(4, parsed.Length);
        Assert.Equal(exePath, parsed[0]);
        Assert.Equal("--idle-seconds=90", parsed[1]);
        Assert.Equal(@"--dir=D:\Shot Folder\", parsed[2]);
        Assert.Equal(ProcessPrivilegeHelper.WaitForInstanceArgument, parsed[3]);
    }

    [Fact]
    public void TryRestartUnelevated_ValidElevatedSession_UsesExplorerPrimaryTokenAndClosesAllHandles()
    {
        FakeDowngradeBackend backend = new()
        {
            CurrentElevated = true,
            ShellWindowHandle = new nint(0x1001),
            ShellProcessId = 4321u,
            ShellTokenElevated = false
        };

        const string exePath = @"C:\My Tools\ScreenshotApp.App.Windows.exe";
        bool ok = ProcessPrivilegeHelper.TryRestartUnelevatedCore(
            exePath,
            ["--idle-seconds=120"],
            requireFileExists: false,
            backend,
            out string? error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.True(backend.EnabledImpersonatePrivilege);
        Assert.Equal(exePath, backend.LastApplicationPath);
        Assert.Equal(@"C:\My Tools", backend.LastWorkingDirectory);
        Assert.NotNull(backend.LastCommandLine);

        string[] parsed = ParseWindowsCommandLine(backend.LastCommandLine!);
        Assert.Equal([exePath, "--idle-seconds=120", ProcessPrivilegeHelper.WaitForInstanceArgument], parsed);
        Assert.Equal(backend.CreatedPrimaryTokenHandle, backend.LastUsedPrimaryToken);
        Assert.Empty(backend.OpenHandles);
    }

    [Fact]
    public void TryRestartUnelevated_RejectsDotnetHostOrNonElevatedProcessWithoutCallingShell()
    {
        FakeDowngradeBackend elevatedBackend = new() { CurrentElevated = true };
        bool dotnetOk = ProcessPrivilegeHelper.TryRestartUnelevatedCore(
            @"C:\Program Files\dotnet\dotnet.exe",
            null,
            requireFileExists: false,
            elevatedBackend,
            out string? dotnetError);
        Assert.False(dotnetOk);
        Assert.NotNull(dotnetError);
        Assert.False(elevatedBackend.ShellWindowQueried);

        FakeDowngradeBackend standardBackend = new() { CurrentElevated = false };
        bool standardOk = ProcessPrivilegeHelper.TryRestartUnelevatedCore(
            @"D:\app\ScreenshotApp.App.Windows.exe",
            null,
            requireFileExists: false,
            standardBackend,
            out string? standardError);
        Assert.False(standardOk);
        Assert.NotNull(standardError);
        Assert.False(standardBackend.ShellWindowQueried);
    }

    [Fact]
    public void TryRestartUnelevated_WhenExplorerMissingOrElevated_FailsSafelyWithoutFakeDowngradeOrHandleLeak()
    {
        FakeDowngradeBackend noShellBackend = new()
        {
            CurrentElevated = true,
            ShellWindowHandle = nint.Zero
        };
        bool noShellOk = ProcessPrivilegeHelper.TryRestartUnelevatedCore(
            @"D:\app\ScreenshotApp.App.Windows.exe",
            null,
            requireFileExists: false,
            noShellBackend,
            out string? noShellError);
        Assert.False(noShellOk);
        Assert.Contains("Explorer", noShellError!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(noShellBackend.OpenHandles);

        FakeDowngradeBackend elevatedShellBackend = new()
        {
            CurrentElevated = true,
            ShellWindowHandle = new nint(0x1002),
            ShellProcessId = 4322u,
            ShellTokenElevated = true
        };
        bool elevatedShellOk = ProcessPrivilegeHelper.TryRestartUnelevatedCore(
            @"D:\app\ScreenshotApp.App.Windows.exe",
            null,
            requireFileExists: false,
            elevatedShellBackend,
            out string? elevatedShellError);
        Assert.False(elevatedShellOk);
        Assert.Contains("管理员权限", elevatedShellError!, StringComparison.Ordinal);
        Assert.False(elevatedShellBackend.CreateProcessCalled);
        Assert.Empty(elevatedShellBackend.OpenHandles);
    }

    [Theory]
    [InlineData(NativeMethods.ErrorServiceDisabled, "Secondary Logon")]
    [InlineData(NativeMethods.ErrorPrivilegeNotHeld, "模拟特权")]
    [InlineData(NativeMethods.ErrorAccessDenied, "拒绝")]
    public void TryRestartUnelevated_WhenCreateProcessWithTokenFails_ReturnsActionableErrorAndClosesHandles(
        int win32Error,
        string expectedKeyword)
    {
        FakeDowngradeBackend backend = new()
        {
            CurrentElevated = true,
            ShellWindowHandle = new nint(0x1003),
            ShellProcessId = 4323u,
            ShellTokenElevated = false,
            CreateProcessError = win32Error
        };

        bool ok = ProcessPrivilegeHelper.TryRestartUnelevatedCore(
            @"D:\app\ScreenshotApp.App.Windows.exe",
            null,
            requireFileExists: false,
            backend,
            out string? error);

        Assert.False(ok);
        Assert.NotNull(error);
        Assert.Contains(expectedKeyword, error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(win32Error.ToString(CultureInfo.InvariantCulture), error, StringComparison.Ordinal);
        Assert.Empty(backend.OpenHandles);
    }

    private sealed class FakeDowngradeBackend : IProcessDowngradeBackend
    {
        private nint _nextHandle = new(0x2000);

        public uint CurrentProcessId { get; set; } = 9999u;

        public bool CurrentElevated { get; set; }

        public nint ShellWindowHandle { get; set; }

        public uint ShellProcessId { get; set; }

        public bool ShellTokenElevated { get; set; }

        public int CreateProcessError { get; set; }

        public bool EnabledImpersonatePrivilege { get; private set; }

        public bool ShellWindowQueried { get; private set; }

        public bool CreateProcessCalled { get; private set; }

        public nint CreatedPrimaryTokenHandle { get; private set; }

        public nint LastUsedPrimaryToken { get; private set; }

        public string? LastApplicationPath { get; private set; }

        public string? LastCommandLine { get; private set; }

        public string? LastWorkingDirectory { get; private set; }

        public HashSet<nint> OpenHandles { get; } = [];

        public bool IsCurrentProcessElevated() => CurrentElevated;

        public void TryEnableImpersonatePrivilege() => EnabledImpersonatePrivilege = true;

        public nint GetShellWindow()
        {
            ShellWindowQueried = true;
            return ShellWindowHandle;
        }

        public uint GetWindowProcessId(nint hWnd) => hWnd == ShellWindowHandle ? ShellProcessId : 0u;

        public nint OpenProcessForTokenQuery(uint processId, out int win32Error)
        {
            win32Error = 0;
            return AllocateHandle();
        }

        public bool OpenProcessTokenForDuplicate(nint processHandle, out nint tokenHandle, out int win32Error)
        {
            win32Error = 0;
            tokenHandle = AllocateHandle();
            return true;
        }

        public bool TryIsTokenElevated(nint tokenHandle, out bool isElevated, out int win32Error)
        {
            win32Error = 0;
            isElevated = ShellTokenElevated;
            return true;
        }

        public bool DuplicatePrimaryToken(nint existingToken, out nint primaryToken, out int win32Error)
        {
            win32Error = 0;
            primaryToken = AllocateHandle();
            CreatedPrimaryTokenHandle = primaryToken;
            return true;
        }

        public bool CreateProcessWithToken(
            nint primaryToken,
            string applicationPath,
            string commandLine,
            string workingDirectory,
            out nint processHandle,
            out nint threadHandle,
            out int win32Error)
        {
            CreateProcessCalled = true;
            LastUsedPrimaryToken = primaryToken;
            LastApplicationPath = applicationPath;
            LastCommandLine = commandLine;
            LastWorkingDirectory = workingDirectory;

            if (CreateProcessError != 0)
            {
                processHandle = nint.Zero;
                threadHandle = nint.Zero;
                win32Error = CreateProcessError;
                return false;
            }

            processHandle = AllocateHandle();
            threadHandle = AllocateHandle();
            win32Error = 0;
            return true;
        }

        public void CloseHandle(nint handle)
        {
            Assert.True(OpenHandles.Remove(handle), $"Attempted to close unknown or already-closed handle 0x{handle:X}.");
        }

        private nint AllocateHandle()
        {
            nint handle = _nextHandle;
            _nextHandle += 4;
            OpenHandles.Add(handle);
            return handle;
        }
    }

    private static string[] ParseWindowsCommandLine(string commandLine)
    {
        nint argv = CommandLineToArgvW(commandLine, out int argc);
        Assert.NotEqual(nint.Zero, argv);
        try
        {
            string[] result = new string[argc];
            for (int i = 0; i < argc; i++)
            {
                nint ptr = Marshal.ReadIntPtr(argv, i * nint.Size);
                result[i] = Marshal.PtrToStringUni(ptr) ?? string.Empty;
            }

            return result;
        }
        finally
        {
            _ = LocalFree(argv);
        }
    }
}
