using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using ScreenshotApp.Mcp;
using ScreenshotApp.Platform.Abstractions.Mcp;
using ScreenshotApp.Platform.Windows.Mcp;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Mcp;

public sealed class Win32McpPipeServerTests
{
    [Fact]
    public void WindowsCurrentUserSid_MatchesWindowsIdentityUserSid()
    {
        string pInvokeSid = WindowsCurrentUserSid.ResolveCurrentUserSid();
        string identitySid = Win32McpPipeServer.ResolveCurrentUserSid().Value;

        Assert.Equal(identitySid, pInvokeSid);
        Assert.Equal(
            McpPipeNaming.ComputePipeNameForSid(identitySid),
            Win32McpPipeServer.ResolveDefaultPipeNameForCurrentUser());
    }

    [Fact]
    public void CreatePipeSecurity_AndLivePipeAcl_AllowCurrentUserAndExplicitlyDenyNetworkAndAnonymous()
    {
        SecurityIdentifier currentUser = Win32McpPipeServer.ResolveCurrentUserSid();
        SecurityIdentifier networkSid = new(WellKnownSidType.NetworkSid, null);
        SecurityIdentifier anonymousSid = new(WellKnownSidType.AnonymousSid, null);
        SecurityIdentifier worldSid = new(WellKnownSidType.WorldSid, null);

        string pipeName = $"SnapLoom.Mcp.Test.{Guid.NewGuid():N}";
        using Win32McpPipeServer server = new(pipeName);
        Assert.False(server.IsListening);
        Assert.Null(server.ActivePipeSecurity);

        server.StartListening((frame, _) => Task.FromResult(frame));
        Assert.True(server.IsListening);

        PipeSecurity? liveSecurity = server.ActivePipeSecurity;
        Assert.NotNull(liveSecurity);

        AssertPipeAcl(Win32McpPipeServer.CreatePipeSecurity(currentUser), currentUser, networkSid, anonymousSid, worldSid);
        AssertPipeAcl(liveSecurity!, currentUser, networkSid, anonymousSid, worldSid);
    }

    [Fact]
    public async Task UnstartedServer_HasZeroListenerAndClientMapsToNotRunningOrDisabled()
    {
        string pipeName = $"SnapLoom.Mcp.Test.Disabled.{Guid.NewGuid():N}";
        using Win32McpPipeServer server = new(pipeName);

        Assert.False(server.IsListening);
        Assert.Null(server.ActivePipeSecurity);

        NamedPipeMcpIpcClient client = new(pipeName);
        McpIpcFrame request = McpIpcProtocol.CreateJsonFrame(
            McpIpcMessageType.ListStagedCapturesRequest,
            new McpListStagedCapturesRequest("TestHost"));

        McpIpcTransportException ex = await Assert.ThrowsAsync<McpIpcTransportException>(() =>
            client.SendAsync(request, connectTimeoutMs: 250, readTimeout: TimeSpan.FromSeconds(2)));

        Assert.Equal(McpIpcErrorCodes.NotRunningOrDisabled, ex.ErrorCode);
    }

    [Fact]
    public async Task ShortConnectionRoundTrip_AndDelayedCaptureResponse_WorkSequentially()
    {
        string pipeName = $"SnapLoom.Mcp.Test.RoundTrip.{Guid.NewGuid():N}";
        using Win32McpPipeServer server = new(pipeName);
        server.StartListening(async (frame, ct) =>
        {
            if (frame.Type == McpIpcMessageType.ListStagedCapturesRequest)
            {
                return McpIpcProtocol.CreateJsonFrame(
                    McpIpcMessageType.ListStagedCapturesResponse,
                    new McpListStagedCapturesResponse([]));
            }

            if (frame.Type == McpIpcMessageType.RequestUserCaptureRequest)
            {
                await Task.Delay(80, ct);
                return McpIpcProtocol.CreateJsonFrame(
                    McpIpcMessageType.RequestUserCaptureResponse,
                    new McpRequestUserCaptureResponse(McpCaptureRequestStatuses.UserDeclined, "Declined in test"));
            }

            return frame;
        });

        NamedPipeMcpIpcClient client = new(pipeName);

        McpIpcFrame listResp = await client.SendAsync(
            McpIpcProtocol.CreateJsonFrame(McpIpcMessageType.ListStagedCapturesRequest, new McpListStagedCapturesRequest("Cursor")),
            connectTimeoutMs: 1000,
            readTimeout: TimeSpan.FromSeconds(5));
        Assert.Equal(McpIpcMessageType.ListStagedCapturesResponse, listResp.Type);

        McpIpcFrame captureResp = await client.SendAsync(
            McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.RequestUserCaptureRequest,
                new McpRequestUserCaptureRequest("req-1", "Cursor", "Need UI", 15, false, 1568, false)),
            connectTimeoutMs: 1000,
            readTimeout: TimeSpan.FromSeconds(5));
        Assert.Equal(McpIpcMessageType.RequestUserCaptureResponse, captureResp.Type);
        McpRequestUserCaptureResponse parsed = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureResponse>(captureResp.Payload);
        Assert.Equal(McpCaptureRequestStatuses.UserDeclined, parsed.Status);
    }

    [Fact]
    public async Task ClientDisconnectDuringPendingCapture_CancelsServerHandlerPromptly()
    {
        string pipeName = $"SnapLoom.Mcp.Test.Cancel.{Guid.NewGuid():N}";
        TaskCompletionSource<bool> handlerStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> handlerCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using Win32McpPipeServer server = new(pipeName);
        server.StartListening(async (frame, ct) =>
        {
            handlerStarted.TrySetResult(true);
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            catch (OperationCanceledException)
            {
                handlerCancelled.TrySetResult(true);
                throw;
            }

            return frame;
        });

        NamedPipeMcpIpcClient client = new(pipeName);
        using CancellationTokenSource clientCts = new();
        Task<McpIpcFrame> inFlight = client.SendAsync(
            McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.RequestUserCaptureRequest,
                new McpRequestUserCaptureRequest("req-cancel", "Cursor", "Wait", 60, false, 1568, false)),
            connectTimeoutMs: 1000,
            readTimeout: TimeSpan.FromSeconds(10),
            cancellationToken: clientCts.Token);

        Assert.True(await handlerStarted.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        await clientCts.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inFlight.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.True(await handlerCancelled.Task.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public void FirstPipeInstance_BlocksPipeSquatting_AndDisposeReleasesPipeCleanly()
    {
        string pipeName = $"SnapLoom.Mcp.Test.Squat.{Guid.NewGuid():N}";
        using Win32McpPipeServer first = new(pipeName);
        first.StartListening((frame, _) => Task.FromResult(frame));

        using (Win32McpPipeServer squatter = new(pipeName))
        {
            _ = Assert.ThrowsAny<Exception>(() => squatter.StartListening((frame, _) => Task.FromResult(frame)));
            Assert.False(squatter.IsListening);
        }

        first.Dispose();
        Assert.False(first.IsListening);

        using Win32McpPipeServer rebound = new(pipeName);
        rebound.StartListening((frame, _) => Task.FromResult(frame));
        Assert.True(rebound.IsListening);
    }

    private static void AssertPipeAcl(
        PipeSecurity security,
        SecurityIdentifier currentUser,
        SecurityIdentifier networkSid,
        SecurityIdentifier anonymousSid,
        SecurityIdentifier worldSid)
    {
        AuthorizationRuleCollection rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        List<PipeAccessRule> pipeRules = rules.Cast<PipeAccessRule>().ToList();

        Assert.Contains(pipeRules, r =>
            r.IdentityReference.Equals(currentUser) &&
            r.AccessControlType == AccessControlType.Allow &&
            r.PipeAccessRights.HasFlag(PipeAccessRights.FullControl));

        Assert.Contains(pipeRules, r =>
            r.IdentityReference.Equals(networkSid) &&
            r.AccessControlType == AccessControlType.Deny);

        Assert.Contains(pipeRules, r =>
            r.IdentityReference.Equals(anonymousSid) &&
            r.AccessControlType == AccessControlType.Deny);

        Assert.DoesNotContain(pipeRules, r =>
            r.IdentityReference.Equals(worldSid) &&
            r.AccessControlType == AccessControlType.Allow);
    }
}
