using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.AgentInstaller;
using ControlR.Web.Server.Services.DeviceManagement;
using ControlR.Web.Server.Services.ServiceAccounts;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

public class DevicesControllerCreateDeviceTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task CreateDevice_ConcurrentRequests_WithSingleUseKey_OnlyOneSucceeds()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(
      tenantId: tenant.Id,
      email: "test@example.com",
      presets: [PermissionPresets.DeviceSuperUser, PermissionPresets.AgentInstaller]);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Single Use Key");

    var tasks = Enumerable.Range(0, 5).Select(async _ =>
    {
      using var client = testServer.CreateClient();
      var deviceDto = CreateDeviceDto(tenant.Id);
      var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);
      return await client.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);
    });

    var responses = await Task.WhenAll(tasks);
    var successCount = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
    var failureCount = responses.Count(r => !r.IsSuccessStatusCode);

    Assert.Equal(1, successCount);
    Assert.Equal(4, failureCount);
  }

  [Fact]
  public async Task CreateDevice_DeviceIdExistsInOtherTenant_Rejected()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenantA = await services.CreateTestTenant();
    var tenantB = await services.CreateTestTenant();

    var deviceInA = await services.CreateTestDevice(tenantA.Id);

    var userB = await services.CreateTestUser(
      tenantId: tenantB.Id,
      email: "cross-tenant@example.com",
      presets: [PermissionPresets.DeviceSuperUser, PermissionPresets.AgentInstaller]);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenantB.Id,
      creatorId: userB.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Cross-Tenant Key");

    var deviceDto = CreateDeviceDto(tenantB.Id, deviceId: deviceInA.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(
      HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

    using var scope = services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var dbDevice = await db.Devices
      .IgnoreQueryFilters()
      .FirstOrDefaultAsync(d => d.Id == deviceInA.Id, cancellationToken: TestContext.Current.CancellationToken);
    Assert.NotNull(dbDevice);
    Assert.Equal(tenantA.Id, dbDevice.TenantId);
  }

  [Fact]
  public async Task CreateDevice_ExistingDevice_ServerServiceAccountKey_DisabledAccount_Forbidden()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var existingDevice = await services.CreateTestDevice(tenant.Id);

    var saManager = services.GetRequiredService<IServiceAccountManager>();
    var saResult = await saManager.CreateForServer(
      $"server-sa-{Guid.NewGuid():N}",
      null,
      ServiceAccountAccessMode.Unrestricted,
      TestContext.Current.CancellationToken);
    Assert.True(saResult.IsSuccess);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: saResult.Value.Id,
      creatorKind: InstallerKeyCreatorKind.ServerServiceAccount,
      allowedUses: null,
      expiration: null,
      friendlyName: "Server SA Key");

    using (var scope = services.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var sa = await db.ServiceAccounts
        .IgnoreQueryFilters()
        .FirstAsync(x => x.Id == saResult.Value.Id, TestContext.Current.CancellationToken);
      sa.IsEnabled = false;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var deviceDto = CreateDeviceDto(tenant.Id, deviceId: existingDevice.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(
      HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
  }

  [Fact]
  public async Task CreateDevice_ExistingDevice_ServerServiceAccountKey_EnabledAccount_Succeeds()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var existingDevice = await services.CreateTestDevice(tenant.Id);

    var saManager = services.GetRequiredService<IServiceAccountManager>();
    var saResult = await saManager.CreateForServer(
      $"server-sa-{Guid.NewGuid():N}",
      null,
      ServiceAccountAccessMode.Unrestricted,
      TestContext.Current.CancellationToken);
    Assert.True(saResult.IsSuccess);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: saResult.Value.Id,
      creatorKind: InstallerKeyCreatorKind.ServerServiceAccount,
      allowedUses: null,
      expiration: null,
      friendlyName: "Server SA Key");

    var deviceDto = CreateDeviceDto(tenant.Id, deviceId: existingDevice.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(
      HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
  }

  [Fact]
  public async Task CreateDevice_ExistingDevice_UpdatesDeviceProperties()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(
      tenantId: tenant.Id,
      email: "test@example.com",
      presets: [PermissionPresets.DeviceSuperUser, PermissionPresets.AgentInstaller]);

    var existingDevice = await services.CreateTestDevice(tenant.Id);
    var originalName = existingDevice.Name;

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Test Key");

    var updatedDeviceDto = CreateDeviceDto(tenant.Id, deviceId: existingDevice.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(updatedDeviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    using var scope = services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var dbDevice = await db.Devices.FirstOrDefaultAsync(d => d.Id == existingDevice.Id, cancellationToken: TestContext.Current.CancellationToken);
    Assert.NotNull(dbDevice);
    Assert.NotEqual(originalName, dbDevice.Name);
    Assert.Equal(updatedDeviceDto.Name, dbDevice.Name);
  }

  [Theory]
  [InlineData(SystemPlatform.Windows)]
  [InlineData(SystemPlatform.Linux)]
  [InlineData(SystemPlatform.MacOs)]
  public async Task CreateDevice_ExistingDevice_WithAuthorizedUser_Succeeds(SystemPlatform platform)
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(
      tenantId: tenant.Id,
      email: "authorized@example.com",
      presets: [PermissionPresets.DeviceSuperUser, PermissionPresets.AgentInstaller]);

    var existingDevice = await services.CreateTestDevice(tenant.Id);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Test Key");

    var deviceDto = CreateDeviceDto(tenant.Id, deviceId: existingDevice.Id, platform: platform);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
  }

  [Fact]
  public async Task CreateDevice_ExistingDevice_WithDeletedKeyCreator_Fails()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(
      tenantId: tenant.Id,
      email: "test@example.com",
      presets: [PermissionPresets.DeviceSuperUser, PermissionPresets.AgentInstaller]);

    var existingDevice = await services.CreateTestDevice(tenant.Id);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Test Key");

    using (var scope = services.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var userEntity = await db.Users.FirstAsync(u => u.Id == user.Id, cancellationToken: TestContext.Current.CancellationToken);
      db.Users.Remove(userEntity);
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var deviceDto = CreateDeviceDto(tenant.Id, deviceId: existingDevice.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
  }

  [Fact]
  public async Task CreateDevice_ExistingDevice_WithDisabledServiceAccountKey_Fails()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var existingDevice = await services.CreateTestDevice(tenant.Id);
    var serviceAccount = await CreateServiceAccountWithAgentInstall(services, tenant.Id);

    using (var scope = services.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var account = await db.ServiceAccounts.FirstAsync(x => x.Id == serviceAccount.Id, TestContext.Current.CancellationToken);
      account.IsEnabled = false;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: serviceAccount.Id,
      creatorKind: InstallerKeyCreatorKind.TenantServiceAccount,
      allowedUses: null,
      expiration: null,
      friendlyName: "Service Account Key");

    var deviceDto = CreateDeviceDto(tenant.Id, deviceId: existingDevice.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
  }

  [Fact]
  public async Task CreateDevice_ExistingDevice_WithTenantServiceAccountKey_WithAgentInstall_Succeeds()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var existingDevice = await services.CreateTestDevice(tenant.Id);
    var serviceAccount = await CreateServiceAccountWithAgentInstall(services, tenant.Id);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: serviceAccount.Id,
      creatorKind: InstallerKeyCreatorKind.TenantServiceAccount,
      allowedUses: null,
      expiration: null,
      friendlyName: "Service Account Key");

    var deviceDto = CreateDeviceDto(tenant.Id, deviceId: existingDevice.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
  }

  [Fact]
  public async Task CreateDevice_ExistingDevice_WithTenantServiceAccountKey_WithDeviceDeny_Forbidden()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var existingDevice = await services.CreateTestDevice(tenant.Id);
    var serviceAccount = await CreateServiceAccountWithAgentInstall(services, tenant.Id);

    using (var scope = services.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      db.PermissionAssignments.Add(new PermissionAssignment
      {
        PrincipalKind = PermissionPrincipalKind.ServiceAccount,
        PrincipalId = serviceAccount.Id,
        PermissionName = PermissionNames.AgentInstall,
        Effect = PermissionEffect.Deny,
        ScopeKind = PermissionScopeKind.Device,
        ScopeId = existingDevice.Id,
        IsEnabled = true,
        OwningTenantId = tenant.Id
      });
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: serviceAccount.Id,
      creatorKind: InstallerKeyCreatorKind.TenantServiceAccount,
      allowedUses: null,
      expiration: null,
      friendlyName: "Service Account Key");

    var deviceDto = CreateDeviceDto(tenant.Id, deviceId: existingDevice.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
  }

  [Fact]
  public async Task CreateDevice_ExistingDevice_WithUnauthorizedUser_Fails()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var deviceOwner = await services.CreateTestUser(
      tenantId: tenant.Id,
      email: "owner@test.com",
      presets: [PermissionPresets.DeviceSuperUser, PermissionPresets.AgentInstaller]);
    var unauthorizedUser = await services.CreateTestUser(tenant.Id, "unauthorized@test.com");

    var existingDevice = await services.CreateTestDevice(tenant.Id);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: unauthorizedUser.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Unauthorized Key");

    var deviceDto = CreateDeviceDto(tenant.Id, deviceId: existingDevice.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
  }

  [Fact]
  public async Task CreateDevice_MultipleDevices_WithUsageBasedKey_TracksUsagesCorrectly()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 5,
      expiration: null,
      friendlyName: "Multi-Use Key");

    var deviceIds = new List<Guid>();

    for (var i = 0; i < 5; i++)
    {
      var deviceDto = CreateDeviceDto(tenant.Id);
      deviceIds.Add(deviceDto.Id);
      var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

      var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);
      Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    var deviceDto6 = CreateDeviceDto(tenant.Id);
    var requestDto6 = new InternalDtos.CreateDeviceRequestDto(deviceDto6, installerKey.Id, installerKey.KeySecret, TagIds: null);
    var response6 = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto6, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response6.StatusCode);
  }

  [Fact]
  public async Task CreateDevice_NewDevice_SetsIsOnlineToFalse()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Test Key");

    var deviceDto = CreateDeviceDto(tenant.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    var resultDevice = await response.Content.ReadFromJsonAsync<InternalDtos.DeviceResponseDto>(cancellationToken: TestContext.Current.CancellationToken);
    Assert.NotNull(resultDevice);
    Assert.False(resultDevice.IsOnline);

    using var scope = services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var dbDevice = await db.Devices.FirstOrDefaultAsync(d => d.Id == deviceDto.Id, cancellationToken: TestContext.Current.CancellationToken);
    Assert.NotNull(dbDevice);
    Assert.False(dbDevice.IsOnline);
  }

  [Fact]
  public async Task CreateDevice_NewDevice_WithCompromisedKey_Fails()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Compromised Key");

    var revoke = await keyManager.RevokeKey(
      installerKey.Id,
      InstallerKeyRevokedReason.Compromised,
      TestActors.UserPrincipal(user.Id, tenant.Id),
      tenant.Id,
      TestContext.Current.CancellationToken);
    Assert.True(revoke.IsSuccess);

    var deviceDto = CreateDeviceDto(tenant.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    var problem = await response.Content.ReadFromJsonAsync<ProblemDetailsDto>(cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal("Key has been revoked and its agents are being uninstalled", problem!.Detail);
  }

  [Fact]
  public async Task CreateDevice_NewDevice_WithEmptyDeviceId_Fails()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Test Key");

    var deviceDto = CreateDeviceDto(tenant.Id, deviceId: Guid.Empty);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
  }

  [Fact]
  public async Task CreateDevice_NewDevice_WithExhaustedUsageBasedKey_Fails()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Single Use Key");

    var deviceDto1 = CreateDeviceDto(tenant.Id);
    var requestDto1 = new InternalDtos.CreateDeviceRequestDto(deviceDto1, installerKey.Id, installerKey.KeySecret, TagIds: null);
    var response1 = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto1, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, response1.StatusCode);

    var deviceDto2 = CreateDeviceDto(tenant.Id);
    var requestDto2 = new InternalDtos.CreateDeviceRequestDto(deviceDto2, installerKey.Id, installerKey.KeySecret, TagIds: null);
    var response2 = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto2, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response2.StatusCode);
    var problem = await response2.Content.ReadFromJsonAsync<ProblemDetailsDto>(cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal("Key has no allowed installs remaining", problem!.Detail);
  }

  [Fact]
  public async Task CreateDevice_NewDevice_WithExpiredTimeBasedKey_Fails()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: testServer.TimeProvider.GetUtcNow().AddHours(1),
      friendlyName: "Time Based Key");

    testServer.TimeProvider.Advance(TimeSpan.FromHours(2));

    var deviceDto = CreateDeviceDto(tenant.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    var problem = await response.Content.ReadFromJsonAsync<ProblemDetailsDto>(cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal("Key has expired", problem!.Detail);
  }

  [Fact]
  public async Task CreateDevice_NewDevice_WithForeignTenantTag_OnlyTenantTagsAreApplied()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var otherTenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(
      tenant.Id, presets: [PermissionPresets.DeviceSuperUser, PermissionPresets.AgentInstaller]);

    var ownTag = new Tag { Id = Guid.NewGuid(), Name = "Own Tag", TenantId = tenant.Id };
    var foreignTag = new Tag { Id = Guid.NewGuid(), Name = "Foreign Tag", TenantId = otherTenant.Id };
    using (var scope = services.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      db.Tags.AddRange(ownTag, foreignTag);
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Test Key");

    var deviceDto = CreateDeviceDto(tenant.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(
      deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: [ownTag.Id, foreignTag.Id]);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    using var scope2 = services.CreateScope();
    await using var db2 = scope2.ServiceProvider.GetRequiredService<AppDb>();
    var dbDevice = await db2.Devices
      .IgnoreQueryFilters()
      .Include(d => d.Tags)
      .FirstOrDefaultAsync(d => d.Id == deviceDto.Id, cancellationToken: TestContext.Current.CancellationToken);
    Assert.NotNull(dbDevice);
    Assert.NotNull(dbDevice.Tags);
    Assert.Single(dbDevice.Tags);
    Assert.Equal(ownTag.Id, dbDevice.Tags[0].Id);
  }

  [Fact]
  public async Task CreateDevice_NewDevice_WithInvalidKeySecret_Fails()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Test Key");

    var deviceDto = CreateDeviceDto(tenant.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, "wrong-secret", TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    var problem = await response.Content.ReadFromJsonAsync<ProblemDetailsDto>(cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal("Invalid key secret", problem!.Detail);
  }

  [Fact]
  public async Task CreateDevice_NewDevice_WithNonExistentKeyId_Fails()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();

    var deviceDto = CreateDeviceDto(tenant.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, Guid.NewGuid(), "some-secret", TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    var problem = await response.Content.ReadFromJsonAsync<ProblemDetailsDto>(cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal("Key not found", problem!.Detail);
  }

  [Theory]
  [InlineData(SystemPlatform.Windows)]
  [InlineData(SystemPlatform.Linux)]
  [InlineData(SystemPlatform.MacOs)]
  public async Task CreateDevice_NewDevice_WithPersistentKey_Succeeds(SystemPlatform platform)
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Test Persistent Key");

    var deviceDto = CreateDeviceDto(tenant.Id, platform: platform);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    var resultDevice = await response.Content.ReadFromJsonAsync<InternalDtos.DeviceResponseDto>(cancellationToken: TestContext.Current.CancellationToken);
    Assert.NotNull(resultDevice);
    Assert.Equal(deviceDto.Id, resultDevice.Id);
    Assert.Equal(deviceDto.Name, resultDevice.Name);
    Assert.Equal(platform, resultDevice.Platform);
    Assert.False(resultDevice.IsOnline);
  }

  [Theory]
  [InlineData(SystemPlatform.Windows)]
  [InlineData(SystemPlatform.Linux)]
  [InlineData(SystemPlatform.MacOs)]
  public async Task CreateDevice_NewDevice_WithSingleUseKey_KeySurvivesAfterUse(SystemPlatform platform)
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Single Use Key");

    var deviceDto = CreateDeviceDto(tenant.Id, platform: platform);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    using var scope = services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var key = await db.AgentInstallerKeys.FirstOrDefaultAsync(k => k.Id == installerKey.Id, cancellationToken: TestContext.Current.CancellationToken);

    Assert.NotNull(key);
  }

  [Theory]
  [InlineData(SystemPlatform.Windows)]
  [InlineData(SystemPlatform.Linux)]
  [InlineData(SystemPlatform.MacOs)]
  public async Task CreateDevice_NewDevice_WithTags_TagsAreApplied(SystemPlatform platform)
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(
      tenant.Id, presets: [PermissionPresets.DeviceSuperUser, PermissionPresets.AgentInstaller]);

    using var scope = services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var tag1 = new Tag { Id = Guid.NewGuid(), Name = "Tag1", TenantId = tenant.Id };
    var tag2 = new Tag { Id = Guid.NewGuid(), Name = "Tag2", TenantId = tenant.Id };
    db.Tags.AddRange(tag1, tag2);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Test Key");

    var deviceDto = CreateDeviceDto(tenant.Id, platform: platform);
    var tags = new[] { tag1.Id, tag2.Id };
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: tags);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    var createdDevice = await db.Devices
      .Include(d => d.Tags)
      .FirstOrDefaultAsync(d => d.Id == deviceDto.Id, cancellationToken: TestContext.Current.CancellationToken);

    Assert.NotNull(createdDevice);
    Assert.NotNull(createdDevice.Tags);
    Assert.Equal(2, createdDevice.Tags.Count);
    Assert.Contains(createdDevice.Tags, t => t.Id == tag1.Id);
    Assert.Contains(createdDevice.Tags, t => t.Id == tag2.Id);
  }

  [Theory]
  [InlineData(SystemPlatform.Windows)]
  [InlineData(SystemPlatform.Linux)]
  [InlineData(SystemPlatform.MacOs)]
  public async Task CreateDevice_NewDevice_WithTimeBasedKey_Succeeds(SystemPlatform platform)
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: testServer.TimeProvider.GetUtcNow().AddHours(1),
      friendlyName: "Time Based Key");

    var deviceDto = CreateDeviceDto(tenant.Id, platform: platform);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
  }

  [Theory]
  [InlineData(SystemPlatform.Windows)]
  [InlineData(SystemPlatform.Linux)]
  [InlineData(SystemPlatform.MacOs)]
  public async Task CreateDevice_NewDevice_WithUsageBasedKey_ConsumesOneUsage(SystemPlatform platform)
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 3,
      expiration: null,
      friendlyName: "Test Usage Key");

    var deviceDto = CreateDeviceDto(tenant.Id, platform: platform);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    using var scope = services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var key = await db.AgentInstallerKeys
      .Include(k => k.Usages)
      .FirstOrDefaultAsync(k => k.Id == installerKey.Id, cancellationToken: TestContext.Current.CancellationToken);

    Assert.NotNull(key);
    Assert.Single(key.Usages);
    Assert.Equal(deviceDto.Id, key.Usages.First().DeviceId);
  }

  [Fact]
  public async Task CreateDevice_PersistentKey_CanBeUsedMultipleTimes()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Persistent Key");

    for (var i = 0; i < 10; i++)
    {
      var deviceDto = CreateDeviceDto(tenant.Id);
      var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

      var response = await httpClient.PostAsJsonAsync(HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);
      Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    using var scope = services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var key = await db.AgentInstallerKeys
      .Include(k => k.Usages)
      .FirstOrDefaultAsync(k => k.Id == installerKey.Id, cancellationToken: TestContext.Current.CancellationToken);

    Assert.NotNull(key);
    Assert.Equal(10, key.Usages.Count);
  }

  [Fact]
  public async Task CreateDevice_ReinstalledUnderSecondKey_StoresCurrentInstallerKeyId()
  {
    // PostgreSQL, because the in-memory provider never enforces the Devices foreign key.
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput, useInMemoryDatabase: false);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(
      tenantId: tenant.Id,
      email: "reinstall-key@example.com",
      presets: [PermissionPresets.DeviceSuperUser, PermissionPresets.AgentInstaller]);
    var deviceDto = CreateDeviceDto(tenant.Id);
    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();

    var firstKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: "First Key");

    var firstRequest = new InternalDtos.CreateDeviceRequestDto(
      deviceDto, firstKey.Id, firstKey.KeySecret, TagIds: null);
    var firstResponse = await httpClient.PostAsJsonAsync(
      HttpConstants.Agent.DevicesEndpoint, firstRequest, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

    var payloadText = await firstResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    using (var payload = JsonDocument.Parse(payloadText))
    {
      Assert.Equal(firstKey.Id.ToString(), payload.RootElement.GetProperty("agentInstallerKeyId").GetString());
    }

    using (var scope = services.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var dbDevice = await db.Devices.FirstOrDefaultAsync(
        d => d.Id == deviceDto.Id, cancellationToken: TestContext.Current.CancellationToken);
      Assert.NotNull(dbDevice);
      Assert.Equal(firstKey.Id, dbDevice.AgentInstallerKeyId);
      Assert.NotNull(await db.AgentInstallerKeys.FirstOrDefaultAsync(
        k => k.Id == firstKey.Id, cancellationToken: TestContext.Current.CancellationToken));
    }

    var secondKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Second Key");

    var secondRequest = new InternalDtos.CreateDeviceRequestDto(
      deviceDto, secondKey.Id, secondKey.KeySecret, TagIds: null);
    var secondResponse = await httpClient.PostAsJsonAsync(
      HttpConstants.Agent.DevicesEndpoint, secondRequest, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);

    using (var scope = services.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var dbDevice = await db.Devices.FirstOrDefaultAsync(
        d => d.Id == deviceDto.Id, cancellationToken: TestContext.Current.CancellationToken);
      Assert.NotNull(dbDevice);
      Assert.Equal(secondKey.Id, dbDevice.AgentInstallerKeyId);
    }
  }

  [Fact]
  public async Task CreateDevice_WhenKeyIsSpentAndDeviceIsNew_Rejected()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(
      tenantId: tenant.Id,
      email: $"spent-new-{Guid.NewGuid():N}@example.com",
      presets: [PermissionPresets.DeviceSuperUser, PermissionPresets.AgentInstaller]);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Spent New Device Key");

    var firstDto = CreateDeviceDto(tenant.Id);
    var first = await httpClient.PostAsJsonAsync(
      HttpConstants.Agent.DevicesEndpoint,
      new InternalDtos.CreateDeviceRequestDto(firstDto, installerKey.Id, installerKey.KeySecret, TagIds: null),
      TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, first.StatusCode);

    var secondDto = CreateDeviceDto(tenant.Id);
    var second = await httpClient.PostAsJsonAsync(
      HttpConstants.Agent.DevicesEndpoint,
      new InternalDtos.CreateDeviceRequestDto(secondDto, installerKey.Id, installerKey.KeySecret, TagIds: null),
      TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
  }

  [Fact]
  public async Task CreateDevice_WhenKeyIsSpentAndInstallerIsRerun_SucceedsWithoutConsuming()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(
      tenantId: tenant.Id,
      email: $"spent-rerun-{Guid.NewGuid():N}@example.com",
      presets: [PermissionPresets.DeviceSuperUser, PermissionPresets.AgentInstaller]);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Spent Rerun Key");

    var deviceDto = CreateDeviceDto(tenant.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: null);

    var first = await httpClient.PostAsJsonAsync(
      HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, first.StatusCode);

    // Re-running the installer presents the same device id and the now-spent key. The endpoint's own
    // pre-check must not refuse it before enrollment is reached.
    var rerun = await httpClient.PostAsJsonAsync(
      HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, rerun.StatusCode);

    using var scope = services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var key = await db.AgentInstallerKeys.SingleAsync(x => x.Id == installerKey.Id, TestContext.Current.CancellationToken);
    Assert.Equal(1, key.UsedCount);

    // The repeat presentation is still recorded, so a leaked key's reuse stays visible.
    Assert.Equal(
      2,
      await db.AgentInstallerKeyUsages.CountAsync(x => x.AgentInstallerKeyId == installerKey.Id, TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CreateDevice_WithTags_ServerServiceAccountKey_DisabledAccount_Forbidden()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var tagId = Guid.NewGuid();
    using (var scope = services.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      db.Tags.Add(new Tag { Id = tagId, Name = "Test Tag", TenantId = tenant.Id });
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var saManager = services.GetRequiredService<IServiceAccountManager>();
    var saResult = await saManager.CreateForServer(
      $"server-sa-{Guid.NewGuid():N}",
      null,
      ServiceAccountAccessMode.Unrestricted,
      TestContext.Current.CancellationToken);
    Assert.True(saResult.IsSuccess);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: saResult.Value.Id,
      creatorKind: InstallerKeyCreatorKind.ServerServiceAccount,
      allowedUses: null,
      expiration: null,
      friendlyName: "Server SA Key");

    using (var scope = services.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var sa = await db.ServiceAccounts
        .IgnoreQueryFilters()
        .FirstAsync(x => x.Id == saResult.Value.Id, TestContext.Current.CancellationToken);
      sa.IsEnabled = false;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var deviceDto = CreateDeviceDto(tenant.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: [tagId]);

    var response = await httpClient.PostAsJsonAsync(
      HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
  }

  [Fact]
  public async Task CreateDevice_WithTags_ServerServiceAccountKey_EnabledAccount_Succeeds()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var tagId = Guid.NewGuid();
    using (var scope = services.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      db.Tags.Add(new Tag { Id = tagId, Name = "Test Tag", TenantId = tenant.Id });
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var saManager = services.GetRequiredService<IServiceAccountManager>();
    var saResult = await saManager.CreateForServer(
      $"server-sa-{Guid.NewGuid():N}",
      null,
      ServiceAccountAccessMode.Unrestricted,
      TestContext.Current.CancellationToken);
    Assert.True(saResult.IsSuccess);

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: saResult.Value.Id,
      creatorKind: InstallerKeyCreatorKind.ServerServiceAccount,
      allowedUses: null,
      expiration: null,
      friendlyName: "Server SA Key");

    var deviceDto = CreateDeviceDto(tenant.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: [tagId]);

    var response = await httpClient.PostAsJsonAsync(
      HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
  }

  [Fact]
  public async Task CreateDevice_WithTags_WithoutTagPermission_Rejected()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(
      tenantId: tenant.Id,
      email: "no-tags@example.com",
      presets: [PermissionPresets.AgentInstaller]);

    var tagId = Guid.NewGuid();
    using (var scope = services.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      db.Tags.Add(new Tag { Id = tagId, Name = "Test Tag", TenantId = tenant.Id });
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "No-Tags Key");

    var deviceDto = CreateDeviceDto(tenant.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: [tagId]);

    var response = await httpClient.PostAsJsonAsync(
      HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

    using var scope2 = services.CreateScope();
    await using var db2 = scope2.ServiceProvider.GetRequiredService<AppDb>();
    var dbDevice = await db2.Devices
      .IgnoreQueryFilters()
      .FirstOrDefaultAsync(d => d.Id == deviceDto.Id, cancellationToken: TestContext.Current.CancellationToken);
    Assert.Null(dbDevice);
  }

  [Fact]
  public async Task CreateDevice_WithTags_WithTagPermission_Succeeds()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();
    var services = testServer.Services;

    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(
      tenantId: tenant.Id,
      email: "with-tags@example.com",
      presets: [PermissionPresets.DeviceSuperUser, PermissionPresets.AgentInstaller]);

    var tagId = Guid.NewGuid();
    using (var scope = services.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      db.Tags.Add(new Tag { Id = tagId, Name = "Test Tag", TenantId = tenant.Id });
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "With-Tags Key");

    var deviceDto = CreateDeviceDto(tenant.Id);
    var requestDto = new InternalDtos.CreateDeviceRequestDto(deviceDto, installerKey.Id, installerKey.KeySecret, TagIds: [tagId]);

    var response = await httpClient.PostAsJsonAsync(
      HttpConstants.Agent.DevicesEndpoint, requestDto, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    using var scope2 = services.CreateScope();
    await using var db2 = scope2.ServiceProvider.GetRequiredService<AppDb>();
    var dbDevice = await db2.Devices
      .IgnoreQueryFilters()
      .Include(d => d.Tags)
      .FirstOrDefaultAsync(d => d.Id == deviceDto.Id, cancellationToken: TestContext.Current.CancellationToken);
    Assert.NotNull(dbDevice);
    Assert.Contains(dbDevice.Tags!, t => t.Id == tagId);
  }

  private static DeviceConnectionContext CreateConnectionContext(Guid? deviceId = null)
  {
    var id = deviceId ?? Guid.NewGuid();
    return new DeviceConnectionContext(
     ConnectionId: $"test-connection-{id}",
     RemoteIpAddress: IPAddress.Parse("192.168.1.100"),
     LastSeen: DateTimeOffset.UtcNow,
     IsOnline: true
    );
  }

  private static DeviceUpdateRequestDto CreateDeviceDto(
    Guid tenantId,
    Guid? deviceId = null,
    SystemPlatform platform = SystemPlatform.Windows)
  {
    var id = deviceId ?? Guid.NewGuid();
    return new DeviceUpdateRequestDto(
      Name: $"Test Device {id}",
      AgentVersion: "1.0.0",
      CpuUtilization: 25.0,
      Id: id,
      Is64Bit: true,
      OsArchitecture: Architecture.X64,
      Platform: platform,
      ProcessorCount: 8,
      OsDescription: GetOsDescription(platform),
      TenantId: tenantId,
      TotalMemory: 16384,
      TotalStorage: 512000,
      UsedMemory: 8192,
      UsedStorage: 256000,
      CurrentUsers: ["TestUser"],
      MacAddresses: ["00:11:22:33:44:55"],
      LocalIpV4: "10.0.0.1",
      LocalIpV6: "fe80::1",
      Drives: [new Drive { Name = "C:", VolumeLabel = "System", TotalSize = 512000, FreeSpace = 256000 }]
    );
  }

  private static async Task<ServiceAccount> CreateServiceAccountWithAgentInstall(IServiceProvider services, Guid tenantId)
  {
    using var scope = services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var serviceAccount = new ServiceAccount
    {
      Name = $"installer-account-{Guid.NewGuid()}",
      Kind = ServiceAccountKind.Tenant,
      TenantId = tenantId,
      IsEnabled = true
    };

    db.ServiceAccounts.Add(serviceAccount);
    db.PermissionAssignments.Add(new PermissionAssignment
    {
      PrincipalKind = PermissionPrincipalKind.ServiceAccount,
      PrincipalId = serviceAccount.Id,
      PermissionName = PermissionNames.AgentInstall,
      Effect = PermissionEffect.Allow,
      ScopeKind = PermissionScopeKind.Tenant,
      ScopeId = tenantId,
      IsEnabled = true,
      OwningTenantId = tenantId
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    return serviceAccount;
  }

  private static string GetOsDescription(SystemPlatform platform)
  {
    return platform switch
    {
      SystemPlatform.Windows => "Windows 11 Pro",
      SystemPlatform.Linux => "Ubuntu 22.04 LTS",
      SystemPlatform.MacOs => "macOS 14.0 Sonoma",
      _ => "Unknown OS"
    };
  }
}
