using ControlR.Agent.Common.Services;
using ControlR.Agent.Shared.Interfaces;
using ControlR.Agent.Shared.Services;
using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.Internal;
using ControlR.Libraries.Api.Contracts.Enums;
using ControlR.Libraries.Api.Contracts.Hubs;
using ControlR.Libraries.Shared.Services.Encryption;
using ControlR.Libraries.Signalr.Client;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Runtime.InteropServices;

namespace ControlR.Agent.Common.Tests;

/// <summary>
///   Pins which beat refusals the agent answers by re-handshaking. A refusal that a handshake cannot clear
///   must not cost the agent a device enumeration, a signature, and a full signed row write on every beat.
/// </summary>
public class AgentAuthenticatorHeartbeatTests
{
  [Fact]
  public async Task Authenticate_CanceledMidHandshake_KeepsGateUntilHandshakeSettles()
  {
    var firstHandshake = new TaskCompletionSource<HubResult<DeviceResponseDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
    var inFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var calls = 0;
    var secondCallAfterFirstSettled = false;

    var server = new Mock<IAgentHub>();
    server
      .Setup(x => x.AuthenticateAgent(It.IsAny<SignedDto<DeviceUpdateRequestDto>>()))
      .Returns(() =>
      {
        calls++;
        if (calls == 1)
        {
          inFlight.SetResult();
          return firstHandshake.Task;
        }

        secondCallAfterFirstSettled = firstHandshake.Task.IsCompleted;
        return Task.FromResult(HubResult.Fail<DeviceResponseDto>("unused"));
      });

    var sut = CreateSut(server.Object);

    using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    var first = sut.Authenticate(cts.Token);
    await inFlight.Task;

    cts.Cancel();
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

    var second = sut.Authenticate(TestContext.Current.CancellationToken);
    firstHandshake.SetResult(HubResult.Fail<DeviceResponseDto>("settled"));
    await second;

    Assert.Equal(2, calls);
    Assert.True(secondCallAfterFirstSettled);
  }

  [Fact]
  public async Task SendHeartbeat_AcceptedBeat_DoesNotReHandshake()
  {
    var server = CreateServer(HubResult.Ok());
    var sut = CreateSut(server.Object);

    await sut.SendHeartbeat(cancellationToken: TestContext.Current.CancellationToken);

    server.Verify(x => x.SendDeviceHeartbeat(It.IsAny<DeviceUpdateRequestDto>()), Times.Once);
    server.Verify(
      x => x.AuthenticateAgent(It.IsAny<SignedDto<DeviceUpdateRequestDto>>()),
      Times.Never);
  }

  [Theory]
  [InlineData(AgentHubRejectionReasons.NotAuthenticated, 1)]
  [InlineData(AgentHubRejectionReasons.DeviceMismatch, 1)]
  [InlineData(AgentHubRejectionReasons.ServerSaturated, 0)]
  public async Task SendHeartbeat_ReHandshakesOnlyForRefusalsAHandshakeCanClear(string reason, int expectedAuths)
  {
    var server = CreateServer(HubResult.Fail(reason));
    var sut = CreateSut(server.Object);

    await sut.SendHeartbeat(cancellationToken: TestContext.Current.CancellationToken);

    // Pin the beat itself, not just the absence of a handshake: an empty SendHeartbeat body would
    // otherwise satisfy a Times.Never assertion without ever reporting telemetry.
    server.Verify(x => x.SendDeviceHeartbeat(It.IsAny<DeviceUpdateRequestDto>()), Times.Once);
    server.Verify(
      x => x.AuthenticateAgent(It.IsAny<SignedDto<DeviceUpdateRequestDto>>()),
      Times.Exactly(expectedAuths));
  }

  [Fact]
  public async Task SendHeartbeat_UsesFailureCodeOverReasonText_WhenCodePresent()
  {
    // A saturated code must not re-handshake even if the sentence looks recoverable, and a recoverable
    // code must re-handshake even if the sentence was reworded by a newer server.
    var superseded = CreateServer(HubResult.Fail(AgentHubRejectionReasons.NotAuthenticated, OperationFailureCode.HeartbeatServerSaturated));
    await CreateSut(superseded.Object).SendHeartbeat(cancellationToken: TestContext.Current.CancellationToken);
    superseded.Verify(x => x.AuthenticateAgent(It.IsAny<SignedDto<DeviceUpdateRequestDto>>()), Times.Never);

    var recoverable = CreateServer(HubResult.Fail("some reworded sentence", OperationFailureCode.HeartbeatNotAuthenticated));
    await CreateSut(recoverable.Object).SendHeartbeat(cancellationToken: TestContext.Current.CancellationToken);
    recoverable.Verify(x => x.AuthenticateAgent(It.IsAny<SignedDto<DeviceUpdateRequestDto>>()), Times.Once);
  }

  [Fact]
  public async Task SendHeartbeat_WhenNotConnected_DoesNotSend()
  {
    var server = CreateServer(HubResult.Ok());
    var sut = CreateSut(server.Object, connected: false);

    await sut.SendHeartbeat(cancellationToken: TestContext.Current.CancellationToken);

    server.Verify(x => x.SendDeviceHeartbeat(It.IsAny<DeviceUpdateRequestDto>()), Times.Never);
  }

  [Fact]
  public async Task SendHeartbeat_WhenTheServerStalls_TheCallerTokenBoundsTheBeatAwait()
  {
    var stalled = new TaskCompletionSource<HubResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    var server = new Mock<IAgentHub>();
    server
      .Setup(x => x.SendDeviceHeartbeat(It.IsAny<DeviceUpdateRequestDto>()))
      .Returns(stalled.Task);
    var sut = CreateSut(server.Object);

    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
    var call = sut.SendHeartbeat(force: true, cts.Token);

    await RunWithinTimeout(call);

    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
  }

  private static DeviceUpdateRequestDto CreateDeviceDto(Guid deviceId)
  {
    return new DeviceUpdateRequestDto(
      Name: "Test Device",
      AgentVersion: "1.0.0",
      CpuUtilization: 10,
      Id: deviceId,
      Is64Bit: true,
      OsArchitecture: Architecture.X64,
      Platform: SystemPlatform.Windows,
      ProcessorCount: 4,
      OsDescription: "Windows 10",
      TenantId: Guid.NewGuid(),
      TotalMemory: 8192,
      TotalStorage: 256000,
      UsedMemory: 4096,
      UsedStorage: 128000,
      CurrentUsers: ["TestUser"],
      MacAddresses: ["00:11:22:33:44:55"],
      LocalIpV4: "10.0.0.2",
      LocalIpV6: "fe80::2",
      Drives: [new Drive { Name = "C:", VolumeLabel = "System", TotalSize = 256000, FreeSpace = 128000 }],
      DnsHostName: "test-device");
  }

  private static Mock<IAgentHub> CreateServer(HubResult beatResult)
  {
    var server = new Mock<IAgentHub>();
    server
      .Setup(x => x.SendDeviceHeartbeat(It.IsAny<DeviceUpdateRequestDto>()))
      .ReturnsAsync(beatResult);
    server
      .Setup(x => x.AuthenticateAgent(It.IsAny<SignedDto<DeviceUpdateRequestDto>>()))
      .ReturnsAsync(HubResult.Fail<DeviceResponseDto>("unused"));
    return server;
  }

  private static AgentAuthenticator CreateSut(IAgentHub server, bool connected = true)
  {
    var hubConnection = new Mock<IHubConnection<IAgentHub>>();
    hubConnection.SetupGet(x => x.IsConnected).Returns(connected);
    hubConnection.SetupGet(x => x.Server).Returns(server);

    var deviceDataGenerator = new Mock<IDeviceInfoProvider>();
    deviceDataGenerator
      .Setup(x => x.GetDeviceInfo())
      .ReturnsAsync(CreateDeviceDto(Guid.NewGuid()));

    var optionsAccessor = new Mock<IOptionsAccessor>();
    optionsAccessor
      .SetupGet(x => x.PrivateKey)
      .Returns(Convert.ToBase64String(new byte[32]));

    var keyProvider = new Mock<IEd25519KeyProvider>();
    keyProvider
      .Setup(x => x.DerivePublicKeyBase64(It.IsAny<string>()))
      .Returns("stored-public-key");

    return new AgentAuthenticator(
      hubConnection.Object,
      deviceDataGenerator.Object,
      optionsAccessor.Object,
      keyProvider.Object,
      TimeProvider.System,
      NullLogger<AgentAuthenticator>.Instance);
  }

  // The stalled server is the state under test, and a build without the WaitAsync bound never
  // completes. The guard turns that hang into a failure instead of a test timeout.
  private static async Task RunWithinTimeout(Task task)
  {
    var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
    Assert.True(ReferenceEquals(completed, task), "The stalled beat await did not complete within the guard.");
  }
}
