
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Libraries.Shared.Services.Encryption;
using ControlR.Libraries.Shared.Services.Locks;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Hubs;
using ControlR.Web.Server.Options;
using ControlR.Web.Server.Services;
using ControlR.Web.Server.Services.AgentAuthentication;
using ControlR.Web.Server.Services.AgentHeartbeat;
using ControlR.Web.Server.Services.AgentInstaller;
using ControlR.Web.Server.Services.Authorization;
using ControlR.Web.Server.Services.DeviceManagement;
using ControlR.Web.Server.Services.Scripts;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// The handshake guard that enforces installer key revocation. Each case drives AuthenticateAgent
/// directly with a mocked caller proxy, which is where the uninstall command is observable.
/// </summary>
public class AgentHubInstallerKeyRevocationTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task AuthenticateAgent_WhenKeyExpiredButNotRevoked_StillAuthenticates()
  {
    await using var fixture = await CreateFixture(expireKey: true);
    fixture.AdvancePastExpiration();

    var result = await fixture.Hub.AuthenticateAgent(fixture.SignedDto);

    Assert.True(result.IsSuccess, result.Reason);
    fixture.Caller.Verify(x => x.UninstallAgent(It.IsAny<string>()), Times.Never);
  }

  [Fact]
  public async Task AuthenticateAgent_WhenKeyRevokedAsCompromisedWithoutPolicy_CommandsUninstall()
  {
    await using var fixture = await CreateFixture();
    await fixture.RevokeKey(InstallerKeyRevokedReason.Compromised);

    var result = await fixture.Hub.AuthenticateAgent(fixture.SignedDto);

    Assert.False(result.IsSuccess);
    fixture.Caller.Verify(x => x.UninstallAgent(InstallerKeyRevocationPolicy.RevocationMessage), Times.Once);
    Assert.False((await fixture.ReadDevice()).IsOnline);
  }

  [Fact]
  public async Task AuthenticateAgent_WhenKeyRevokedWithAutoUninstall_CommandsUninstallAndKeepsRow()
  {
    await using var fixture = await CreateFixture(revokeAutoUninstalls: true);
    await fixture.RevokeKey(InstallerKeyRevokedReason.Retired);
    var lastSeenBefore = (await fixture.ReadDevice()).LastSeen;

    var result = await fixture.Hub.AuthenticateAgent(fixture.SignedDto);

    Assert.False(result.IsSuccess);
    fixture.Caller.Verify(x => x.UninstallAgent(InstallerKeyRevocationPolicy.RevocationMessage), Times.Once);

    var stored = await fixture.ReadDevice();
    Assert.False(stored.IsOnline);
    Assert.Equal(lastSeenBefore, stored.LastSeen);
    Assert.Equal(string.Empty, stored.ConnectionId);
  }

  [Theory]
  [InlineData(true, InstallerKeyRevokedReason.Retired)]
  [InlineData(false, InstallerKeyRevokedReason.Compromised)]
  public async Task AuthenticateAgent_WhenKeyRevokedWithBlocksAuthAndUninstallPolicy_CommandsUninstall(
    bool revokeAutoUninstalls,
    InstallerKeyRevokedReason reason)
  {
    await using var fixture = await CreateFixture(revokeBlocksAuth: true, revokeAutoUninstalls: revokeAutoUninstalls);
    await fixture.RevokeKey(reason);

    var result = await fixture.Hub.AuthenticateAgent(fixture.SignedDto);

    Assert.False(result.IsSuccess);
    fixture.Caller.Verify(x => x.UninstallAgent(InstallerKeyRevocationPolicy.RevocationMessage), Times.Once);
  }

  [Fact]
  public async Task AuthenticateAgent_WhenKeyRevokedWithBlocksAuth_RefusesWithoutUninstalling()
  {
    await using var fixture = await CreateFixture(revokeBlocksAuth: true);
    await fixture.RevokeKey(InstallerKeyRevokedReason.Retired);

    var result = await fixture.Hub.AuthenticateAgent(fixture.SignedDto);

    Assert.False(result.IsSuccess);
    Assert.Equal(InstallerKeyRevocationPolicy.RevocationMessage, result.Reason);
    fixture.Caller.Verify(x => x.UninstallAgent(It.IsAny<string>()), Times.Never);

    var stored = await fixture.ReadDevice();
    Assert.True(stored.IsOnline);
  }

  [Fact]
  public async Task AuthenticateAgent_WhenKeyRevokedWithoutBlocksAuth_StillAuthenticates()
  {
    await using var fixture = await CreateFixture();
    await fixture.RevokeKey(InstallerKeyRevokedReason.Retired);

    var result = await fixture.Hub.AuthenticateAgent(fixture.SignedDto);

    Assert.True(result.IsSuccess, result.Reason);
    fixture.Caller.Verify(x => x.UninstallAgent(It.IsAny<string>()), Times.Never);
    Assert.True((await fixture.ReadDevice()).IsOnline);
  }

  [Fact]
  public async Task OnDisconnectedAsync_WhenConnectionAbortedIsAlreadyCancelled_MarksDeviceOffline()
  {
    await using var fixture = await CreateFixture();
    var handshake = await fixture.Hub.AuthenticateAgent(fixture.SignedDto);
    Assert.True(handshake.IsSuccess, handshake.Reason);
    Assert.True((await fixture.ReadDevice()).IsOnline);

    // SignalR aborts the connection before it raises the disconnect.
    fixture.CallerContext.Setup(x => x.ConnectionAborted).Returns(new CancellationToken(canceled: true));

    await fixture.Hub.OnDisconnectedAsync(null);

    var stored = await fixture.ReadDevice();
    Assert.False(stored.IsOnline);
    Assert.Equal(string.Empty, stored.ConnectionId);
  }

  private static DeviceUpdateRequestDto CreateDeviceDto(Guid deviceId, Guid tenantId) => new(
    Name: "Revocation Device",
    AgentVersion: "1.0.0",
    CpuUtilization: 10,
    Id: deviceId,
    Is64Bit: true,
    OsArchitecture: System.Runtime.InteropServices.Architecture.X64,
    Platform: Libraries.Api.Contracts.Enums.SystemPlatform.Windows,
    ProcessorCount: 4,
    OsDescription: "Windows 11",
    TenantId: tenantId,
    TotalMemory: 8192,
    TotalStorage: 256000,
    UsedMemory: 4096,
    UsedStorage: 128000,
    CurrentUsers: ["TestUser"],
    MacAddresses: ["00:11:22:33:44:55"],
    LocalIpV4: "10.0.0.9",
    LocalIpV6: "fe80::9",
    Drives: []);

  private async Task<RevocationFixture> CreateFixture(
    bool revokeBlocksAuth = false,
    bool revokeAutoUninstalls = false,
    bool expireKey = false)
  {
    var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var scope = testApp.Services.CreateScope();
    var services = scope.ServiceProvider;

    var tenant = await services.CreateTestTenant();
    var deviceId = Guid.NewGuid();
    var keyProvider = new Ed25519KeyProvider(TimeProvider.System, NullLogger<Ed25519KeyProvider>.Instance);
    var keyPair = keyProvider.GenerateKeyPair();
    var publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);
    var device = await services.CreateTestDevice(tenant.Id, deviceId, publicKeyBase64);

    var appDb = services.GetRequiredService<AppDb>();
    var timeProvider = testApp.TimeProvider;

    // The revoke-time uninstaller is inert so the revoke leaves the row online, and the guard alone
    // has to be what takes it offline.
    var keyManager = new AgentInstallerKeyManager(
      timeProvider,
      services.GetRequiredService<IDbContextFactory<AppDb>>(),
      services.GetRequiredService<IPasswordHasher<string>>(),
      services.GetRequiredService<IAuthorizationChangeLogFactory>(),
      services.GetRequiredService<IOptions<AppOptions>>(),
      NullLogger<AgentInstallerKeyManager>.Instance,
      services.GetRequiredService<IAsyncLock>(),
      Mock.Of<IInstallerKeyUninstaller>(),
      services.GetRequiredService<IPermissionEvaluator>(),
      services.GetRequiredService<IResourceDescriptorFactory>());

    var key = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: device.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      keyType: expireKey ? InstallerKeyType.TimeBased : InstallerKeyType.Persistent,
      allowedUses: null,
      expiration: expireKey ? timeProvider.GetLocalNow().AddHours(1) : null,
      friendlyName: "Revocation Key",
      revokeBlocksAuth: revokeBlocksAuth,
      revokeAutoUninstalls: revokeAutoUninstalls);

    var tracked = await appDb.Devices.FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    tracked.AgentInstallerKeyId = key.Id;
    tracked.IsOnline = true;
    await appDb.SaveChangesAsync(TestContext.Current.CancellationToken);

    var caller = new Mock<IAgentHubClient>();
    var clients = new Mock<IHubCallerClients<IAgentHubClient>>();
    clients.Setup(x => x.Caller).Returns(caller.Object);

    var viewerClient = new Mock<IViewerHubClient>();
    var viewerHub = new Mock<IHubContext<ViewerHub, IViewerHubClient>>();
    viewerHub.Setup(x => x.Clients.Group(It.IsAny<string>())).Returns(viewerClient.Object);

    var versionProvider = new Mock<IAgentVersionProvider>();
    versionProvider
      .Setup(x => x.IsAgentOutdated(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync(false);

    var callerContext = new Mock<HubCallerContext>();
    callerContext.Setup(x => x.ConnectionId).Returns("revocation-connection");
    callerContext.Setup(x => x.ConnectionAborted).Returns(CancellationToken.None);
    callerContext.Setup(x => x.Items).Returns(new Dictionary<object, object?>());
    callerContext.Setup(x => x.Features).Returns(new Microsoft.AspNetCore.Http.Features.FeatureCollection());

    var hub = new AgentHub(
      appDb,
      timeProvider,
      viewerHub.Object,
      new AgentAuthenticationManager(
        appDb,
        services.GetRequiredService<IOptions<AppOptions>>(),
        Microsoft.Extensions.Options.Options.Create(new DeveloperOptions()),
        keyProvider,
        NullLogger<AgentAuthenticationManager>.Instance),
      services.GetRequiredService<IDeviceManager>(),
      new Mock<IHubStreamStore>().Object,
      versionProvider.Object,
      Microsoft.Extensions.Options.Options.Create(new DeveloperOptions()),
      Microsoft.Extensions.Options.Options.Create(new ServerLifecycleOptions { DecommissionServer = false }),
      new AgentHeartbeatQueue(),
      Mock.Of<IScriptCatchUpService>(),
      services.GetRequiredService<ILogger<AgentHub>>())
    {
      Clients = clients.Object,
      Context = callerContext.Object
    };

    var signedDto = keyProvider.Sign(CreateDeviceDto(deviceId, tenant.Id), keyPair.PrivateKey, publicKeyBase64);

    return new RevocationFixture(testApp, scope, appDb, hub, caller, callerContext, signedDto, deviceId, key.Id, keyManager, tenant.Id, timeProvider);
  }

  private sealed class RevocationFixture(
    TestApp testApp,
    IServiceScope scope,
    AppDb appDb,
    AgentHub hub,
    Mock<IAgentHubClient> caller,
    Mock<HubCallerContext> callerContext,
    SignedDto<DeviceUpdateRequestDto> signedDto,
    Guid deviceId,
    Guid keyId,
    IAgentInstallerKeyManager keyManager,
    Guid tenantId,
    Microsoft.Extensions.Time.Testing.FakeTimeProvider timeProvider) : IAsyncDisposable
  {
    public Mock<IAgentHubClient> Caller { get; } = caller;
    public Mock<HubCallerContext> CallerContext { get; } = callerContext;
    public AgentHub Hub { get; } = hub;
    public SignedDto<DeviceUpdateRequestDto> SignedDto { get; } = signedDto;

    public void AdvancePastExpiration() => timeProvider.Advance(TimeSpan.FromHours(2));

    public async ValueTask DisposeAsync()
    {
      await appDb.DisposeAsync();
      scope.Dispose();
      await testApp.DisposeAsync();
    }

    public async Task<Device> ReadDevice()
    {
      using var verifyScope = testApp.Services.CreateScope();
      await using var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
      return await verifyDb.Devices
        .IgnoreQueryFilters()
        .FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    }

    public async Task RevokeKey(InstallerKeyRevokedReason reason)
    {
      var result = await keyManager.RevokeKey(keyId, reason, TestActors.UserPrincipal(deviceId, tenantId), tenantId, TestContext.Current.CancellationToken);
      Assert.True(result.IsSuccess, result.Reason);
    }
  }
}
