using System.Security.Claims;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Libraries.Shared.Services.Locks;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Hubs;
using ControlR.Web.Server.Options;
using ControlR.Web.Server.Services;
using ControlR.Web.Server.Services.AgentInstaller;
using ControlR.Web.Server.Services.Authorization;
using ControlR.Web.Server.Services.DeviceManagement;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// The uninstall broadcast a revoke sends to the agents that are still connected. Each case revokes
/// through the manager with mocked hub contexts, so the command sent to each device's connection and
/// the update sent to viewers are observable.
/// </summary>
public class InstallerKeyRevocationBroadcastTests(ITestOutputHelper testOutput)
{
  private const string OnlineConnectionId = "broadcast-online-connection";
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task RevokeKey_WhenAlreadyRevoked_SendsNoSecondUninstall()
  {
    var fixture = await BroadcastFixture.CreateAsync(_testOutput, revokeAutoUninstalls: true, revokeBlocksAuth: false);
    await fixture.RevokeKey(InstallerKeyRevokedReason.Retired);

    // An agent that has not yet processed the command keeps beating, and its beat puts the row back online.
    await fixture.BringOnlineDeviceBackOnline();

    await fixture.RevokeKey(InstallerKeyRevokedReason.Compromised);

    fixture.AgentClient.Verify(x => x.UninstallAgent(It.IsAny<string>()), Times.Once);
    Assert.True((await fixture.ReadDevice(fixture.OnlineDeviceId)).IsOnline);
  }

  [Fact]
  public async Task RevokeKey_WhenRevocationOnlyBlocksAuth_SendsNoUninstall_AndLeavesDevicesOnline()
  {
    var fixture = await BroadcastFixture.CreateAsync(_testOutput, revokeAutoUninstalls: false, revokeBlocksAuth: true);

    await fixture.RevokeKey(InstallerKeyRevokedReason.Retired);

    Assert.Empty(fixture.SentConnectionIds);
    fixture.AgentClient.Verify(x => x.UninstallAgent(It.IsAny<string>()), Times.Never);
    fixture.ViewerClient.Verify(x => x.ReceiveDeviceUpdate(It.IsAny<InternalDtos.DeviceResponseDto>()), Times.Never);
    Assert.Empty(fixture.ViewerGroupNames);
    Assert.True((await fixture.ReadDevice(fixture.OnlineDeviceId)).IsOnline);
  }

  [Theory]
  [InlineData(true, InstallerKeyRevokedReason.Retired)]
  [InlineData(false, InstallerKeyRevokedReason.Compromised)]
  public async Task RevokeKey_WhenRevocationUninstalls_CommandsOnlineDevicesOnly_AndTakesThemOffline(
    bool revokeAutoUninstalls,
    InstallerKeyRevokedReason reason)
  {
    var fixture = await BroadcastFixture.CreateAsync(_testOutput, revokeAutoUninstalls, revokeBlocksAuth: false);
    var lastSeenBefore = (await fixture.ReadDevice(fixture.OnlineDeviceId)).LastSeen;

    await fixture.RevokeKey(reason);

    Assert.Collection(fixture.SentConnectionIds, connectionId => Assert.Equal(OnlineConnectionId, connectionId));
    fixture.AgentClient.Verify(x => x.UninstallAgent(InstallerKeyRevocationPolicy.RevocationMessage), Times.Once);

    var stored = await fixture.ReadDevice(fixture.OnlineDeviceId);
    Assert.False(stored.IsOnline);
    Assert.Equal(string.Empty, stored.ConnectionId);
    Assert.Equal(lastSeenBefore, stored.LastSeen);

    fixture.ViewerClient.Verify(
      x => x.ReceiveDeviceUpdate(It.Is<InternalDtos.DeviceResponseDto>(dto =>
        dto.Id == fixture.OnlineDeviceId &&
        !dto.IsOnline &&
        dto.ConnectionId == string.Empty &&
        dto.LastSeen == lastSeenBefore)),
      Times.Once);
    Assert.Collection(
      fixture.ViewerGroupNames,
      groupName => Assert.Equal(HubGroupNames.DeviceHeartbeat(fixture.OnlineDeviceId), groupName));
  }

  private sealed class BroadcastFixture(
    TestApp testApp,
    IServiceScope scope,
    AgentInstallerKeyManager keyManager,
    Mock<IAgentHubClient> agentClient,
    Mock<IViewerHubClient> viewerClient,
    List<string> sentConnectionIds,
    List<string> viewerGroupNames,
    Guid keyId,
    Guid onlineDeviceId,
    Guid tenantId,
    ClaimsPrincipal caller) : IAsyncDisposable
  {
    public Mock<IAgentHubClient> AgentClient { get; } = agentClient;
    public Guid OnlineDeviceId { get; } = onlineDeviceId;
    public List<string> SentConnectionIds { get; } = sentConnectionIds;
    public Mock<IViewerHubClient> ViewerClient { get; } = viewerClient;
    public List<string> ViewerGroupNames { get; } = viewerGroupNames;

    public static async Task<BroadcastFixture> CreateAsync(
      ITestOutputHelper testOutput,
      bool revokeAutoUninstalls,
      bool revokeBlocksAuth)
    {
      var testApp = await TestAppBuilder.CreateTestApp(testOutput);
      var scope = testApp.Services.CreateScope();
      var services = scope.ServiceProvider;

      var tenant = await services.CreateTestTenant();
      var user = await services.CreateTestUser(tenant.Id, $"broadcast-{Guid.NewGuid():N}@test.local");
      var onlineDeviceId = Guid.NewGuid();
      var offlineDeviceId = Guid.NewGuid();
      await services.CreateTestDevice(tenant.Id, onlineDeviceId);
      await services.CreateTestDevice(tenant.Id, offlineDeviceId);

      var agentClient = new Mock<IAgentHubClient>();
      var sentConnectionIds = new List<string>();
      var agentClients = new Mock<IHubClients<IAgentHubClient>>();
      agentClients
        .Setup(x => x.Client(It.IsAny<string>()))
        .Returns((string connectionId) =>
        {
          sentConnectionIds.Add(connectionId);
          return agentClient.Object;
        });
      var agentHub = new Mock<IHubContext<AgentHub, IAgentHubClient>>();
      agentHub.Setup(x => x.Clients).Returns(agentClients.Object);

      var viewerClient = new Mock<IViewerHubClient>();
      var viewerGroupNames = new List<string>();
      var viewerClients = new Mock<IHubClients<IViewerHubClient>>();
      viewerClients
        .Setup(x => x.Group(It.IsAny<string>()))
        .Returns((string groupName) =>
        {
          viewerGroupNames.Add(groupName);
          return viewerClient.Object;
        });
      var viewerHub = new Mock<IHubContext<ViewerHub, IViewerHubClient>>();
      viewerHub.Setup(x => x.Clients).Returns(viewerClients.Object);

      var versionProvider = new Mock<IAgentVersionProvider>();
      versionProvider
        .Setup(x => x.IsAgentOutdated(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(false);

      var uninstaller = new InstallerKeyUninstaller(
        services.GetRequiredService<IDbContextFactory<AppDb>>(),
        services.GetRequiredService<IDeviceManager>(),
        agentHub.Object,
        viewerHub.Object,
        versionProvider.Object,
        NullLogger<InstallerKeyUninstaller>.Instance);

      var keyManager = new AgentInstallerKeyManager(
        testApp.TimeProvider,
        services.GetRequiredService<IDbContextFactory<AppDb>>(),
        services.GetRequiredService<IPasswordHasher<string>>(),
        services.GetRequiredService<IAuthorizationChangeLogFactory>(),
        services.GetRequiredService<IOptions<AppOptions>>(),
        NullLogger<AgentInstallerKeyManager>.Instance,
        services.GetRequiredService<IAsyncLock>(),
        uninstaller,
        services.GetRequiredService<IPermissionEvaluator>(),
        services.GetRequiredService<IResourceDescriptorFactory>());

      var key = await keyManager.CreateKey(
        tenantId: tenant.Id,
        creatorId: user.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Broadcast Key",
        revokeBlocksAuth: revokeBlocksAuth,
        revokeAutoUninstalls: revokeAutoUninstalls);

      // AppDb is transient, so this context must not outlive the setup: a tracked copy goes stale the
      // moment the revoke writes the row from another context.
      await using var appDb = services.GetRequiredService<AppDb>();
      var onlineDevice = await appDb.Devices.FirstAsync(x => x.Id == onlineDeviceId, TestContext.Current.CancellationToken);
      onlineDevice.AgentInstallerKeyId = key.Id;
      onlineDevice.ConnectionId = OnlineConnectionId;

      var offlineDevice = await appDb.Devices.FirstAsync(x => x.Id == offlineDeviceId, TestContext.Current.CancellationToken);
      offlineDevice.AgentInstallerKeyId = key.Id;
      offlineDevice.IsOnline = false;
      offlineDevice.ConnectionId = string.Empty;

      await appDb.SaveChangesAsync(TestContext.Current.CancellationToken);

      return new BroadcastFixture(
        testApp,
        scope,
        keyManager,
        agentClient,
        viewerClient,
        sentConnectionIds,
        viewerGroupNames,
        key.Id,
        onlineDeviceId,
        tenant.Id,
        TestActors.UserPrincipal(user.Id, tenant.Id));
    }

    public async Task BringOnlineDeviceBackOnline()
    {
      using var writeScope = testApp.Services.CreateScope();
      await using var db = writeScope.ServiceProvider.GetRequiredService<AppDb>();
      var device = await db.Devices.FirstAsync(x => x.Id == OnlineDeviceId, TestContext.Current.CancellationToken);
      device.IsOnline = true;
      device.ConnectionId = OnlineConnectionId;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
      scope.Dispose();
      await testApp.DisposeAsync();
    }

    public async Task<Device> ReadDevice(Guid deviceId)
    {
      using var verifyScope = testApp.Services.CreateScope();
      await using var db = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
      return await db.Devices.FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    }

    public async Task RevokeKey(InstallerKeyRevokedReason reason)
    {
      var result = await keyManager.RevokeKey(keyId, reason, caller, tenantId, TestContext.Current.CancellationToken);
      Assert.True(result.IsSuccess, result.Reason);
    }
  }
}
