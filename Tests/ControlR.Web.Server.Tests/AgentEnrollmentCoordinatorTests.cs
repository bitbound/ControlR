using System.Net;
using System.Runtime.InteropServices;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.AgentInstaller;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

public class AgentEnrollmentCoordinatorTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task Enroll_WhenTheDeviceWriteFails_RollsBackTheUsageRow()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var otherTenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"enroll-rollback-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Rollback Key");

    // The customer belongs to another tenant, so the device write refuses after the usage row is in.
    var otherCustomerId = await CreateCustomer(testApp, otherTenant.Id);
    var deviceDto = CreateDeviceDto(tenant.Id);

    using var scope = testApp.CreateScope();
    var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();

    await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.Enroll(
      installerKey.Id,
      installerKey.KeySecret,
      deviceDto,
      tagIds: null,
      publicKeyBase64: null,
      customerId: otherCustomerId,
      remoteIpAddress: IPAddress.Parse("10.0.0.5"),
      TestContext.Current.CancellationToken));

    await using var assertScope = testApp.Services.CreateAsyncScope();
    await using var db = assertScope.ServiceProvider.GetRequiredService<AppDb>();

    Assert.Empty(await db.AgentInstallerKeyUsages.Where(x => x.AgentInstallerKeyId == installerKey.Id).ToListAsync(TestContext.Current.CancellationToken));
    Assert.Empty(await db.Devices.IgnoreQueryFilters().Where(x => x.Id == deviceDto.Id).ToListAsync(TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task Enroll_WhenTheKeyIsValid_CommitsTheUsageAndDeviceRows()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"enroll-commit-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Commit Key");

    var deviceDto = CreateDeviceDto(tenant.Id);

    using var scope = testApp.CreateScope();
    var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();

    var result = await coordinator.Enroll(
      installerKey.Id,
      installerKey.KeySecret,
      deviceDto,
      tagIds: null,
      publicKeyBase64: null,
      customerId: null,
      remoteIpAddress: IPAddress.Parse("10.0.0.5"),
      TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Reason);

    await using var assertScope = testApp.Services.CreateAsyncScope();
    await using var db = assertScope.ServiceProvider.GetRequiredService<AppDb>();

    var usage = await db.AgentInstallerKeyUsages.SingleAsync(
      x => x.AgentInstallerKeyId == installerKey.Id,
      TestContext.Current.CancellationToken);
    Assert.Equal(deviceDto.Id, usage.DeviceId);
    Assert.Equal("10.0.0.5", usage.RemoteIpAddress);

    var device = await db.Devices.IgnoreQueryFilters().SingleAsync(
      x => x.Id == deviceDto.Id,
      TestContext.Current.CancellationToken);
    Assert.Equal(installerKey.Id, device.AgentInstallerKeyId);
  }

  [Fact]
  public async Task Enroll_WhenTheLastAllowedUseIsTakenTwice_ConsumesItOnce()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"enroll-race-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Last Use Key");

    using var scope = testApp.CreateScope();
    var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();

    var results = await Task.WhenAll(
      Enroll(coordinator, installerKey.Id, installerKey.KeySecret, CreateDeviceDto(tenant.Id)),
      Enroll(coordinator, installerKey.Id, installerKey.KeySecret, CreateDeviceDto(tenant.Id)));

    Assert.Equal(1, results.Count(x => x.IsSuccess));

    await using var assertScope = testApp.Services.CreateAsyncScope();
    await using var db = assertScope.ServiceProvider.GetRequiredService<AppDb>();

    Assert.Equal(
      1,
      await db.AgentInstallerKeyUsages.CountAsync(
        x => x.AgentInstallerKeyId == installerKey.Id,
        TestContext.Current.CancellationToken));
  }

  private static async Task<Guid> CreateCustomer(TestApp testApp, Guid tenantId)
  {
    using var scope = testApp.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var customer = new Customer { TenantId = tenantId, Name = $"Customer {Guid.NewGuid():N}" };
    db.Customers.Add(customer);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    return customer.Id;
  }

  private static DeviceUpdateRequestDto CreateDeviceDto(Guid tenantId)
  {
    var id = Guid.NewGuid();
    return new DeviceUpdateRequestDto(
      Name: $"Enrolled Device {id}",
      AgentVersion: "1.0.0",
      CpuUtilization: 25.0,
      Id: id,
      Is64Bit: true,
      OsArchitecture: Architecture.X64,
      Platform: SystemPlatform.Windows,
      ProcessorCount: 8,
      OsDescription: "Windows 11 Pro",
      TenantId: tenantId,
      TotalMemory: 16384,
      TotalStorage: 512000,
      UsedMemory: 8192,
      UsedStorage: 256000,
      CurrentUsers: ["TestUser"],
      MacAddresses: ["00:11:22:33:44:55"],
      LocalIpV4: "10.0.0.1",
      LocalIpV6: "fe80::1",
      Drives: [new Drive { Name = "C:", VolumeLabel = "System", TotalSize = 512000, FreeSpace = 256000 }]);
  }

  private static Task<Primitives.HttpResult<Device>> Enroll(
    IAgentEnrollmentCoordinator coordinator,
    Guid installerKeyId,
    string installerKeySecret,
    DeviceUpdateRequestDto deviceDto) =>
    coordinator.Enroll(
      installerKeyId,
      installerKeySecret,
      deviceDto,
      tagIds: null,
      publicKeyBase64: null,
      customerId: null,
      remoteIpAddress: IPAddress.Parse("10.0.0.5"),
      TestContext.Current.CancellationToken);
}
