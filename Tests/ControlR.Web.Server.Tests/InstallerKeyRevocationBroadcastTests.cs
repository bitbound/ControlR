using System.Security.Claims;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Libraries.Shared.Services.Locks;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Hubs;
using ControlR.Web.Server.Options;
using ControlR.Web.Server.Primitives;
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
  private const string UnreachableConnectionId = "broadcast-unreachable-connection";
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task RevokeKey_WhenAlreadyRevoked_SendsNoSecondUninstall()
  {
    await using var fixture = await BroadcastFixture.CreateAsync(_testOutput, revokeAutoUninstalls: true, revokeBlocksAuth: false);
    await fixture.RevokeKey(InstallerKeyRevokedReason.Retired);

    // An agent that has not yet processed the command keeps beating, and its beat puts the row back online.
    await fixture.BringOnlineDeviceBackOnline();

    await fixture.RevokeKey(InstallerKeyRevokedReason.Compromised);

    fixture.AgentClient.Verify(x => x.UninstallAgent(It.IsAny<string>()), Times.Once);
    Assert.True((await fixture.ReadDevice(fixture.OnlineDeviceId)).IsOnline);
  }

  [Fact]
  public async Task RevokeKey_WhenOneAgentIsUnreachable_StillCommandsTheRest()
  {
    await using var fixture = await BroadcastFixture.CreateAsync(
      _testOutput, revokeAutoUninstalls: true, revokeBlocksAuth: false, unreachableConnectionId: UnreachableConnectionId);
    await fixture.BringSecondDeviceOnline(UnreachableConnectionId);

    await fixture.RevokeKey(InstallerKeyRevokedReason.Retired);

    fixture.AgentClient.Verify(x => x.UninstallAgent(InstallerKeyRevocationPolicy.RevocationMessage), Times.Once);
    Assert.False((await fixture.ReadDevice(fixture.OnlineDeviceId)).IsOnline);
    Assert.True((await fixture.ReadDevice(fixture.SecondDeviceId)).IsOnline);
    fixture.ViewerClient.Verify(x => x.ReceiveDeviceUpdate(It.IsAny<InternalDtos.DeviceResponseDto>()), Times.Once);
  }

  [Fact]
  public async Task RevokeKey_WhenRevocationOnlyBlocksAuth_SendsNoUninstall_AndLeavesDevicesOnline()
  {
    await using var fixture = await BroadcastFixture.CreateAsync(_testOutput, revokeAutoUninstalls: false, revokeBlocksAuth: true);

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
    await using var fixture = await BroadcastFixture.CreateAsync(_testOutput, revokeAutoUninstalls, revokeBlocksAuth: false);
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

  [Fact]
  public async Task RevokeKey_WhenUninstallBroadcastThrows_StillReturnsSuccess()
  {
    var throwingUninstaller = new Mock<IInstallerKeyUninstaller>();
    throwingUninstaller
      .Setup(x => x.UninstallOnlineDevices(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
      .ThrowsAsync(new InvalidOperationException("Hub unavailable."));
    await using var fixture = await BroadcastFixture.CreateAsync(
      _testOutput, revokeAutoUninstalls: true, revokeBlocksAuth: false, uninstallerOverride: throwingUninstaller.Object);

    var result = await fixture.TryRevokeKey(InstallerKeyRevokedReason.Retired);

    Assert.True(result.IsSuccess, result.Reason);
    var stored = await fixture.KeyManager.TryGetKey(fixture.KeyId, fixture.TenantId);
    Assert.True(stored.IsSuccess);
    Assert.NotNull(stored.Value.RevokedAt);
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
    Guid secondDeviceId,
    Guid tenantId,
    ClaimsPrincipal caller) : IAsyncDisposable
  {
    public Mock<IAgentHubClient> AgentClient { get; } = agentClient;
    public Guid KeyId { get; } = keyId;
    public AgentInstallerKeyManager KeyManager { get; } = keyManager;
    public Guid OnlineDeviceId { get; } = onlineDeviceId;
    public Guid SecondDeviceId { get; } = secondDeviceId;
    public List<string> SentConnectionIds { get; } = sentConnectionIds;
    public Guid TenantId { get; } = tenantId;
    public Mock<IViewerHubClient> ViewerClient { get; } = viewerClient;
    public List<string> ViewerGroupNames { get; } = viewerGroupNames;

    public static async Task<BroadcastFixture> CreateAsync(
      ITestOutputHelper testOutput,
      bool revokeAutoUninstalls,
      bool revokeBlocksAuth,
      string? unreachableConnectionId = null,
      IInstallerKeyUninstaller? uninstallerOverride = null)
    {
      var testApp = await TestAppBuilder.CreateTestApp(testOutput);
      var scope = testApp.Services.CreateScope();
      var services = scope.ServiceProvider;

      var tenant = await services.CreateTestTenant();
      var user = await services.CreateTestUser(tenant.Id, $"broadcast-{Guid.NewGuid():N}@test.local");
      var onlineDeviceId = Guid.NewGuid();
      var secondDeviceId = Guid.NewGuid();
      await services.CreateTestDevice(tenant.Id, onlineDeviceId);
      await services.CreateTestDevice(tenant.Id, secondDeviceId);

      var agentClient = new Mock<IAgentHubClient>();
      var unreachableClient = new Mock<IAgentHubClient>();
      unreachableClient
        .Setup(x => x.UninstallAgent(It.IsAny<string>()))
        .ThrowsAsync(new IOException("Agent is unreachable."));
      var sentConnectionIds = new List<string>();
      var agentClients = new Mock<IHubClients<IAgentHubClient>>();
      agentClients
        .Setup(x => x.Client(It.IsAny<string>()))
        .Returns((string connectionId) =>
        {
          sentConnectionIds.Add(connectionId);
          return connectionId == unreachableConnectionId ? unreachableClient.Object : agentClient.Object;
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
        uninstallerOverride ?? uninstaller,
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

      var secondDevice = await appDb.Devices.FirstAsync(x => x.Id == secondDeviceId, TestContext.Current.CancellationToken);
      secondDevice.AgentInstallerKeyId = key.Id;
      secondDevice.IsOnline = false;
      secondDevice.ConnectionId = string.Empty;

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
        secondDeviceId,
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

    public async Task BringSecondDeviceOnline(string connectionId)
    {
      using var writeScope = testApp.Services.CreateScope();
      await using var db = writeScope.ServiceProvider.GetRequiredService<AppDb>();
      var device = await db.Devices.FirstAsync(x => x.Id == SecondDeviceId, TestContext.Current.CancellationToken);
      device.IsOnline = true;
      device.ConnectionId = connectionId;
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
      var result = await TryRevokeKey(reason);
      Assert.True(result.IsSuccess, result.Reason);
    }

    public async Task<HttpResult> TryRevokeKey(InstallerKeyRevokedReason reason) =>
      await KeyManager.RevokeKey(KeyId, reason, caller, TenantId, TestContext.Current.CancellationToken);
  }
}
