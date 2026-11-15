using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Runtime.InteropServices;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.DeviceManagement;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

public class DeviceManagerTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutputHelper = testOutput;

  [Fact]
  [SuppressMessage("Performance", "CA1861:Avoid constant arrays as arguments", Justification = "Because")]
  public async Task DeviceManager_AddOrUpdate()
  {
    // Arrange
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutputHelper);
    using var scope = testApp.App.Services.CreateScope();
    var deviceManager = scope.ServiceProvider.GetRequiredService<IDeviceManager>();
    scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var deviceId = Guid.NewGuid();
    var tenant = await testApp.Services.CreateTestTenant();
    var tenantId = tenant.Id;
    var tagIds = new[] { Guid.NewGuid(), Guid.NewGuid() };

    // Create test tags
    foreach (var tagId in tagIds)
    {
      db.Tags.Add(new Tag { Id = tagId, Name = $"Tag {tagId}", TenantId = tenantId });
    }
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var deviceDto = new DeviceUpdateRequestDto(
      Name: "Test Device",
      AgentVersion: "1.0.0",
      CpuUtilization: 50,
      Id: deviceId,
      Is64Bit: true,
      OsArchitecture: Architecture.X64,
      Platform: SystemPlatform.Windows,
      ProcessorCount: 8,
      OsDescription: "Windows 10",
      TenantId: tenantId,
      TotalMemory: 16384,
      TotalStorage: 1024000,
      UsedMemory: 8192,
      UsedStorage: 512000,
      CurrentUsers: ["User1", "User2"],
      MacAddresses: ["00:00:00:00:00:01"],
      LocalIpV4: "10.0.0.1",
      LocalIpV6: "fe80::1",
      Drives: [new Drive { Name = "C:", VolumeLabel = "Local Disk", TotalSize = 1024000, FreeSpace = 512000 }],
      DnsHostName: "test-device.contoso.local");

    var connectionContext = new DeviceConnectionContext(
      ConnectionId: "test-connection-id",
      RemoteIpAddress: IPAddress.Parse("127.0.0.1"),
      LastSeen: DateTimeOffset.Now,
      IsOnline: true);

    // Act
    var result = await deviceManager.AddOrUpdate(deviceDto, connectionContext, tagIds);

    // Assert
    Assert.NotNull(result);
    Assert.Equal(deviceId, result.Id);
    Assert.Equal("Test Device", result.Name);
    Assert.Equal("1.0.0", result.AgentVersion);
    Assert.Equal(50, result.CpuUtilization);
    Assert.True(result.Is64Bit);
    Assert.True(result.IsOnline);
    Assert.Equal(Architecture.X64, result.OsArchitecture);
    Assert.Equal(SystemPlatform.Windows, result.Platform);
    Assert.Equal(8, result.ProcessorCount);
    Assert.Equal("test-connection-id", result.ConnectionId);
    Assert.Equal("Windows 10", result.OsDescription);
    Assert.Equal(tenantId, result.TenantId);
    Assert.Equal(16384, result.TotalMemory);
    Assert.Equal(1024000, result.TotalStorage);
    Assert.Equal(8192, result.UsedMemory);
    Assert.Equal(512000, result.UsedStorage);
    Assert.Equal(new[] { "User1", "User2" }, result.CurrentUsers);
    Assert.Equal(new[] { "00:00:00:00:00:01" }, result.MacAddresses);
    Assert.Equal("test-device.contoso.local", result.DnsHostName);
    Assert.Equal("127.0.0.1", result.PublicIpV4);
    Assert.Equal(string.Empty, result.PublicIpV6);
    Assert.Single(result.Drives);
    Assert.Equal("C:", result.Drives[0].Name);

    // Verify tags are associated
    Assert.NotNull(result.Tags);
    Assert.Equal(2, result.Tags.Count);
    Assert.All(result.Tags, tag => Assert.Contains(tag.Id, tagIds));

    // Verify Alias isn't updated (DeviceDto.Alias shouldn't update the entity)
    Assert.Equal(string.Empty, result.Alias);

    // Test update of existing device
    var updatedDto = deviceDto with
    {
      Name = "Updated Device",
      AgentVersion = "1.0.1",
      OsDescription = "Windows 11"
    };

    var updatedResult = await deviceManager.AddOrUpdate(updatedDto, connectionContext, tagIds: null);

    Assert.NotNull(updatedResult);
    Assert.Equal(deviceId, updatedResult.Id);
    Assert.Equal("Updated Device", updatedResult.Name);
    Assert.Equal("1.0.1", updatedResult.AgentVersion);
    Assert.Equal("Windows 11", updatedResult.OsDescription);

    // Verify tags aren't updated since tagIds is null
    Assert.NotNull(updatedResult.Tags);
    Assert.Equal(2, updatedResult.Tags.Count);
  }

  [Fact]
  public async Task DeviceManager_AddOrUpdate_KeepsAnAdminEditThatLandedAfterTheRowWasRead()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutputHelper);
    using var scope = testApp.App.Services.CreateScope();
    var deviceManager = scope.ServiceProvider.GetRequiredService<IDeviceManager>();
    var contextFactory = testApp.Services.GetRequiredService<IDbContextFactory<AppDb>>();
    var tenant = await testApp.Services.CreateTestTenant();
    var deviceId = Guid.NewGuid();
    _ = await testApp.Services.CreateTestDevice(tenant.Id, deviceId);

    var deviceDto = new DeviceUpdateRequestDto(
      Name: "Updated Device",
      AgentVersion: "2.0.0",
      CpuUtilization: 75,
      Id: deviceId,
      Is64Bit: true,
      OsArchitecture: Architecture.X64,
      Platform: SystemPlatform.Windows,
      ProcessorCount: 8,
      OsDescription: "Windows 11",
      TenantId: tenant.Id,
      TotalMemory: 32768,
      TotalStorage: 2048000,
      UsedMemory: 16384,
      UsedStorage: 1024000,
      CurrentUsers: ["User1"],
      MacAddresses: ["00:00:00:00:00:02"],
      LocalIpV4: "192.168.0.1",
      LocalIpV6: "fe80::1",
      Drives: [new Drive { Name = "C:", VolumeLabel = "System", TotalSize = 2048000, FreeSpace = 1024000 }],
      DnsHostName: "updated-device.contoso.local");

    var connectionContext = new DeviceConnectionContext(
      ConnectionId: "test-connection-id",
      RemoteIpAddress: IPAddress.Parse("192.168.1.1"),
      LastSeen: DateTimeOffset.Now,
      IsOnline: true);

    // This call leaves the row in the manager's change tracker, which is how a value goes stale: the next
    // call keeps using the copy it already holds after another context has committed a change to it. The
    // beat path reaches AddOrUpdate the same way, so the stale copy is what its UPDATE would write from.
    _ = await deviceManager.AddOrUpdate(deviceDto, connectionContext);

    await using (var adminDb = await contextFactory.CreateDbContextAsync(TestContext.Current.CancellationToken))
    {
      var row = await adminDb.Devices
        .IgnoreQueryFilters()
        .FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
      row.Alias = "Renamed By Admin";
      await adminDb.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    _ = await deviceManager.AddOrUpdate(deviceDto, connectionContext);

    // Read back through a context that never saw the row. AddOrUpdate marks an existing entity Unchanged
    // rather than Modified, which narrows its UPDATE to the columns that actually differ. Revert that to
    // Modified and this assertion goes red, because the whole row is written from the stale copy and the
    // admin's rename is silently reverted. Device has no concurrency token, so nothing else catches it.
    await using var reader = await contextFactory.CreateDbContextAsync(TestContext.Current.CancellationToken);
    var stored = await reader.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);

    Assert.Equal("Renamed By Admin", stored.Alias);
    Assert.Equal("Updated Device", stored.Name);
  }

  [Fact]
  public async Task DeviceManager_AddOrUpdate_RewritesWhatTheAgentReportsAndKeepsAdminFields()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutputHelper);
    using var scope = testApp.App.Services.CreateScope();
    var deviceManager = scope.ServiceProvider.GetRequiredService<IDeviceManager>();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var deviceId = Guid.NewGuid();
    var tenant = await testApp.Services.CreateTestTenant();
    var tenantId = tenant.Id;
    var tagIds = new[] { Guid.NewGuid(), Guid.NewGuid() };

    // Create test tags
    foreach (var tagId in tagIds)
    {
      db.Tags.Add(new Tag { Id = tagId, Name = $"Tag {tagId}", TenantId = tenantId });
    }

    // Create a device in the database first
    var device = new Device
    {
      Id = deviceId,
      Name = "Original Device",
      AgentVersion = "1.0.0",
      TenantId = tenantId,
      Alias = "Original Alias"
    };
    db.Devices.Add(device);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var deviceDto = new DeviceUpdateRequestDto(
      Name: "Updated Device",
      AgentVersion: "2.0.0",
      CpuUtilization: 75,
      Id: deviceId,
      Is64Bit: true,
      OsArchitecture: Architecture.X64,
      Platform: SystemPlatform.Windows,
      ProcessorCount: 8,
      OsDescription: "Windows 11",
      TenantId: tenantId,
      TotalMemory: 32768,
      TotalStorage: 2048000,
      UsedMemory: 16384,
      UsedStorage: 1024000,
      CurrentUsers: ["User1"],
      MacAddresses: ["00:00:00:00:00:02"],
      LocalIpV4: "192.168.0.1",
      LocalIpV6: "fe80::1",
      Drives: [new Drive { Name = "C:", VolumeLabel = "System", TotalSize = 2048000, FreeSpace = 1024000 }],
      DnsHostName: "updated-device.contoso.local");

    var connectionContext = new DeviceConnectionContext(
      ConnectionId: "test-connection-id",
      RemoteIpAddress: IPAddress.Parse("192.168.1.1"),
      LastSeen: DateTimeOffset.Now,
      IsOnline: true);

    // Act. AddOrUpdate is the call that still accepts tagIds, so this case keeps pinning tag
    // assignment. UpdateDevice no longer does, since beats reach the database only through the sink.
    var updatedDevice = await deviceManager.AddOrUpdate(deviceDto, connectionContext, tagIds);

    Assert.Equal(deviceId, updatedDevice.Id);
    Assert.Equal("Updated Device", updatedDevice.Name);
    Assert.Equal("2.0.0", updatedDevice.AgentVersion);
    Assert.Equal(75, updatedDevice.CpuUtilization);
    Assert.True(updatedDevice.Is64Bit);
    Assert.True(updatedDevice.IsOnline);
    Assert.Equal(Architecture.X64, updatedDevice.OsArchitecture);
    Assert.Equal(SystemPlatform.Windows, updatedDevice.Platform);
    Assert.Equal(8, updatedDevice.ProcessorCount);
    Assert.Equal("test-connection-id", updatedDevice.ConnectionId);
    Assert.Equal("Windows 11", updatedDevice.OsDescription);
    Assert.Equal(tenantId, updatedDevice.TenantId);
    Assert.Equal("updated-device.contoso.local", updatedDevice.DnsHostName);

    // Verify tags are associated
    Assert.NotNull(updatedDevice.Tags);
    Assert.Equal(2, updatedDevice.Tags.Count);
    Assert.All(updatedDevice.Tags, tag => Assert.Contains(tag.Id, tagIds));

    // Verify Alias isn't updated (DeviceDto.Alias shouldn't update the entity)
    Assert.Equal("Original Alias", updatedDevice.Alias);

    // Test update with non-existent device ID
    var nonExistentDto = deviceDto with { Id = Guid.NewGuid() };
    var failResult = await deviceManager.UpdateDevice(nonExistentDto, connectionContext);
    Assert.False(failResult.IsSuccess);
    Assert.Equal("Device does not exist in the database.", failResult.Reason);
  }

  [Fact]
  public async Task DeviceManager_MarkDeviceOffline_OnlyTheConnectionThatStillOwnsTheRowCanTakeItOffline()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutputHelper);
    using var scope = testApp.App.Services.CreateScope();
    var deviceManager = scope.ServiceProvider.GetRequiredService<IDeviceManager>();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var tenant = await testApp.Services.CreateTestTenant();
    var deviceId = Guid.NewGuid();

    // The helper claims the row for "test-connection-id", which is the owner for this test.
    _ = await testApp.Services.CreateTestDevice(tenant.Id, deviceId);
    var lastSeen = DateTimeOffset.UtcNow;

    // A disconnect for a connection the agent already gave up must not take a live row offline. The write
    // used to be unconditional, so a slow disconnect clobbered a reconnect that had already claimed the row
    // and stored a connected agent as offline, with nothing to recover it until the agent reconnected.
    var staleResult = await deviceManager.MarkDeviceOffline(deviceId, "the-replaced-connection", lastSeen);
    Assert.False(staleResult.IsSuccess);

    var stored = await db.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    Assert.True(stored.IsOnline);
    Assert.Equal("test-connection-id", stored.ConnectionId);

    // The owner still can. Without this half, everything above also holds for a predicate that never
    // matches anything, or for a row that was never there.
    var result = await deviceManager.MarkDeviceOffline(deviceId, "test-connection-id", lastSeen);
    Assert.True(result.IsSuccess, result.Reason);

    stored = await db.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    Assert.False(stored.IsOnline);
    Assert.Equal(string.Empty, stored.ConnectionId);
  }

  [Fact]
  public async Task DeviceManager_UpdateDevice_RejectsCrossTenantMove()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutputHelper);
    using var scope = testApp.App.Services.CreateScope();
    var deviceManager = scope.ServiceProvider.GetRequiredService<IDeviceManager>();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var deviceId = Guid.NewGuid();
    var tenantA = await testApp.Services.CreateTestTenant();
    var tenantB = await testApp.Services.CreateTestTenant();

    db.Devices.Add(new Device
    {
      Id = deviceId,
      Name = "Original Device",
      AgentVersion = "1.0.0",
      TenantId = tenantA.Id,
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var deviceDto = new DeviceUpdateRequestDto(
      Name: "Updated Device",
      AgentVersion: "2.0.0",
      CpuUtilization: 75,
      Id: deviceId,
      Is64Bit: true,
      OsArchitecture: Architecture.X64,
      Platform: SystemPlatform.Windows,
      ProcessorCount: 8,
      OsDescription: "Windows 11",
      TenantId: tenantB.Id,
      TotalMemory: 32768,
      TotalStorage: 2048000,
      UsedMemory: 16384,
      UsedStorage: 1024000,
      CurrentUsers: ["User1"],
      MacAddresses: ["00:00:00:00:00:02"],
      LocalIpV4: "192.168.0.1",
      LocalIpV6: "fe80::1",
      Drives: [new Drive { Name = "C:", VolumeLabel = "System", TotalSize = 2048000, FreeSpace = 1024000 }],
      DnsHostName: "updated-device.contoso.local");

    var connectionContext = new DeviceConnectionContext(
      ConnectionId: "test-connection-id",
      RemoteIpAddress: IPAddress.Parse("192.168.1.1"),
      LastSeen: DateTimeOffset.Now,
      IsOnline: true);

    var result = await deviceManager.UpdateDevice(deviceDto, connectionContext);

    Assert.False(result.IsSuccess);

    var dbDevice = await db.Devices
      .IgnoreQueryFilters()
      .FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken: TestContext.Current.CancellationToken);
    Assert.NotNull(dbDevice);
    Assert.Equal(tenantA.Id, dbDevice.TenantId);
  }
}