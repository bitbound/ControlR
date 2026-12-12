using Bitbound.SimpleMessenger;
using ControlR.Agent.Common.Interfaces;
using ControlR.Agent.Common.Services;
using ControlR.Agent.Common.Services.Ipc;
using ControlR.Agent.Common.Services.FileManager;
using ControlR.Agent.Common.Services.Pwsh;
using ControlR.Agent.Common.Services.Scripts;
using ControlR.Agent.Common.Services.Terminal;
using ControlR.Agent.Shared.Interfaces;
using ControlR.Agent.Shared.Services;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using ControlR.Libraries.Api.Contracts.Dtos.IpcDtos;
using ControlR.Libraries.Api.Contracts.Dtos.RemoteControlDtos;
using ControlR.Libraries.Api.Contracts.Hubs;
using ControlR.Libraries.Ipc;
using ControlR.Libraries.Ipc.Interfaces;
using ControlR.Libraries.Shared.Services.FileSystem;
using ControlR.Libraries.Shared.Services.Processes;
using ControlR.Libraries.Shared.Services;
using ControlR.Libraries.Shared.Primitives;
using ControlR.Libraries.Signalr.Client;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;

namespace ControlR.Agent.Common.Tests;

public class AgentHubClientPermissionPreflightTests
{
  [Fact]
  public async Task CreateRemoteControlSession_FailsBeforeForwarding_WhenPreflightIsDenied()
  {
    var targetProcessId = 4242;
    var desktopClientRpc = new Mock<IDesktopClientRpcService>();
    desktopClientRpc
      .Setup(x => x.CheckOsPermissions(It.IsAny<CheckOsPermissionsIpcDto>()))
      .ReturnsAsync(new CheckOsPermissionsResponseIpcDto(false, "Remote control permission is missing."));

    var ipcServer = new Mock<IIpcServer>();
    ipcServer.SetupGet(x => x.Client).Returns(desktopClientRpc.Object);

    var serverStore = CreateIpcServerStore(targetProcessId, ipcServer.Object);
    var sut = CreateSut(serverStore.Object);

    var result = await sut.CreateRemoteControlSession(new RemoteControlSessionRequestDto(
      SessionId: Guid.NewGuid(),
      WebsocketUri: new Uri("wss://localhost:5001"),
      TargetSystemSession: 1,
      TargetProcessId: targetProcessId,
      DeviceId: Guid.NewGuid(),
      NotifyUserOnSessionStart: false,
      RequireConsent: false)
    {
      ViewerConnectionId = "viewer-1",
      ViewerName = "Test Viewer"
    });

    Assert.False(result.IsSuccess);
    Assert.Equal("Remote control permission is missing.", result.Reason);

    desktopClientRpc.Verify(
      x => x.CheckOsPermissions(It.Is<CheckOsPermissionsIpcDto>(dto =>
        dto.TargetProcessId == targetProcessId && dto.Scope == DesktopClientPermissionScope.RemoteControl)),
      Times.Once);
    desktopClientRpc.Verify(x => x.ReceiveRemoteControlRequest(It.IsAny<RemoteControlRequestIpcDto>()), Times.Never);
  }

  [Fact]
  public async Task CreateRemoteControlSession_ForwardsRequestToDesktopClient_WhenPreflightIsGranted()
  {
    var targetProcessId = 4243;
    var sessionId = Guid.NewGuid();

    var desktopClientRpc = new Mock<IDesktopClientRpcService>();
    desktopClientRpc
      .Setup(x => x.CheckOsPermissions(It.IsAny<CheckOsPermissionsIpcDto>()))
      .ReturnsAsync(new CheckOsPermissionsResponseIpcDto(true, null));
    desktopClientRpc
      .Setup(x => x.ReceiveRemoteControlRequest(It.IsAny<RemoteControlRequestIpcDto>()))
      .ReturnsAsync(Result.Ok());

    var ipcServer = new Mock<IIpcServer>();
    ipcServer.SetupGet(x => x.Client).Returns(desktopClientRpc.Object);

    var serverStore = CreateIpcServerStore(targetProcessId, ipcServer.Object);
    var sut = CreateSut(serverStore.Object);

    var result = await sut.CreateRemoteControlSession(new RemoteControlSessionRequestDto(
      SessionId: sessionId,
      WebsocketUri: new Uri("wss://localhost:5001"),
      TargetSystemSession: 1,
      TargetProcessId: targetProcessId,
      DeviceId: Guid.NewGuid(),
      NotifyUserOnSessionStart: false,
      RequireConsent: false)
    {
      ViewerConnectionId = "viewer-1",
      ViewerName = "Test Viewer"
    });

    Assert.True(result.IsSuccess);
    desktopClientRpc.Verify(
      x => x.ReceiveRemoteControlRequest(It.Is<RemoteControlRequestIpcDto>(dto =>
        dto.SessionId == sessionId && dto.TargetProcessId == targetProcessId)),
      Times.Once);
  }

  [Fact]
  public async Task DispatchScript_QueuesTheJob_InsteadOfRunningItOnTheHubCallback()
  {
    // A script runs off the hub dispatch loop, so a long one cannot delay other messages on this
    // connection. Awaits the handler here, or runs the script inline, would undo that.
    var dispatchQueue = new Mock<IScriptDispatchQueue>();
    var pwshRunner = new Mock<IPwshCommandRunner>();
    var sut = CreateSut(Mock.Of<IIpcServerStore>(), dispatchQueue, pwshRunner);
    var request = new ScriptDispatchRequestDto(Guid.NewGuid(), Guid.NewGuid(), "Write-Host 'hi'", TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));

    // The queue declines a run id it already holds, which is the agent's own duplicate-dispatch guard.
    // Declining is not an error the hub callback should surface.
    _ = dispatchQueue.Setup(x => x.TryAdd(request)).Returns(false);

    await sut.DispatchScript(request);

    dispatchQueue.Verify(x => x.TryAdd(request), Times.Once);
    pwshRunner.Verify(
      x => x.Execute(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
      Times.Never);
  }

  [Fact]
  public async Task RequestDesktopPreview_FailsBeforeForwarding_WhenPreflightIsDenied()
  {
    var targetProcessId = 4243;
    var desktopClientRpc = new Mock<IDesktopClientRpcService>();
    desktopClientRpc
      .Setup(x => x.CheckOsPermissions(It.IsAny<CheckOsPermissionsIpcDto>()))
      .ReturnsAsync(new CheckOsPermissionsResponseIpcDto(false, "Desktop preview permission is missing."));

    var ipcServer = new Mock<IIpcServer>();
    ipcServer.SetupGet(x => x.Client).Returns(desktopClientRpc.Object);

    var serverStore = CreateIpcServerStore(targetProcessId, ipcServer.Object);
    var sut = CreateSut(serverStore.Object);

    var result = await sut.RequestDesktopPreview(new DesktopPreviewRequestDto(
      RequesterId: Guid.NewGuid(),
      StreamId: Guid.NewGuid(),
      TargetProcessId: targetProcessId));

    Assert.False(result.IsSuccess);
    Assert.Equal("Desktop preview permission is missing.", result.Reason);

    desktopClientRpc.Verify(
      x => x.CheckOsPermissions(It.Is<CheckOsPermissionsIpcDto>(dto =>
        dto.TargetProcessId == targetProcessId && dto.Scope == DesktopClientPermissionScope.DesktopPreview)),
      Times.Once);
    desktopClientRpc.Verify(x => x.GetDesktopPreview(It.IsAny<DesktopPreviewRequestIpcDto>()), Times.Never);
  }

  private static Mock<IIpcServerStore> CreateIpcServerStore(int targetProcessId, IIpcServer ipcServer)
  {
    var process = new Mock<IProcess>();
    process.SetupGet(x => x.Id).Returns(targetProcessId);

    IpcServerRecord? serverRecord = new(process.Object, ipcServer);
    var serverStore = new Mock<IIpcServerStore>();
    serverStore
      .Setup(x => x.TryGetServer(targetProcessId, out serverRecord))
      .Returns(true);

    return serverStore;
  }

  private static AgentHubClient CreateSut(
    IIpcServerStore serverStore,
    Mock<IScriptDispatchQueue>? dispatchQueue = null,
    Mock<IPwshCommandRunner>? pwshRunner = null)
  {
    var systemEnvironment = new Mock<ISystemEnvironment>();
    systemEnvironment.SetupGet(x => x.IsDebug).Returns(true);

    return new AgentHubClient(
      Mock.Of<IHubConnection<IAgentHub>>(),
      systemEnvironment.Object,
      Mock.Of<IMessenger>(),
      Mock.Of<ITerminalStore>(),
      Mock.Of<IDesktopSessionProvider>(),
      serverStore,
      Mock.Of<IDesktopClientFileVerifier>(),
      Mock.Of<IHostApplicationLifetime>(),
      Mock.Of<IOptionsAccessor>(),
      Mock.Of<IProcessManager>(),
      Mock.Of<IPowerControl>(),
      pwshRunner?.Object ?? Mock.Of<IPwshCommandRunner>(),
      Mock.Of<ILocalSocketProxy>(),
      Mock.Of<IFileManager>(),
      Mock.Of<IFileSystem>(),
      Mock.Of<IFileSystemPathProvider>(),
      Mock.Of<IDeviceInfoProvider>(),
      Mock.Of<IDesktopClientRepairCoordinator>(),
      Mock.Of<IAgentMaintenanceService>(),
      Mock.Of<IWakeOnLanService>(),
      Mock.Of<IAgentAuthenticator>(),
      dispatchQueue?.Object ?? Mock.Of<IScriptDispatchQueue>(),
      Mock.Of<IRetryer>(),
      Mock.Of<ILogger<AgentHubClient>>());
  }
}
