using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Libraries.Shared.Services.Encryption;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Hubs;
using ControlR.Web.Server.Options;
using ControlR.Web.Server.Primitives;
using ControlR.Web.Server.Services;
using ControlR.Web.Server.Services.AgentHeartbeat;
using ControlR.Web.Server.Services.DeviceManagement;
using ControlR.Web.Server.Services.Scripts;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using System.Security.Claims;

namespace ControlR.Web.Server.Tests;

/// <summary>
///   Pins the per-method trust boundary on <see cref="AgentHub"/>. The hub is intentionally anonymous,
///   so these checks stop a keyless or unenrolled device from being adopted, and stop a beat from being
///   accepted from a connection that never proved who it is.
/// </summary>
public class AgentHubDeviceUpdateSecurityTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task AuthenticateAgent_ExistingKeylessDevice_IsRejected()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: false);

    var deviceId = Guid.NewGuid();
    _ = await fixture.Services.CreateTestDevice(fixture.TenantId, deviceId);

    var keyPair = fixture.KeyProvider.GenerateKeyPair();
    var publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);
    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, fixture.TenantId),
      keyPair.PrivateKey,
      publicKeyBase64);

    var result = await fixture.Hub.AuthenticateAgent(signedDto);

    Assert.False(result.IsSuccess);
    Assert.Equal("Device requires enrollment.", result.Reason);

    var device = await fixture.AppDb.Devices.FindAsync(
      [deviceId],
      TestContext.Current.CancellationToken);
    Assert.NotNull(device);
    Assert.Empty(device.PublicKey);
  }

  [Fact]
  public async Task AuthenticateAgent_KnownDeviceWithMismatchedKeyAndSelfBootstrapDisabled_IsRejected()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: false);

    var deviceId = Guid.NewGuid();
    var storedKeyPair = fixture.KeyProvider.GenerateKeyPair();
    var storedPublicKeyBase64 = Convert.ToBase64String(storedKeyPair.PublicKey);
    _ = await fixture.Services.CreateTestDevice(fixture.TenantId, deviceId, storedPublicKeyBase64);

    var callerKeyPair = fixture.KeyProvider.GenerateKeyPair();
    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, fixture.TenantId),
      callerKeyPair.PrivateKey,
      Convert.ToBase64String(callerKeyPair.PublicKey));

    var result = await fixture.Hub.AuthenticateAgent(signedDto);

    Assert.False(result.IsSuccess);
    Assert.Equal("Signature verification failed.", result.Reason);

    var device = await fixture.AppDb.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    Assert.Equal(storedPublicKeyBase64, device.PublicKey);
  }

  [Fact]
  public async Task AuthenticateAgent_KnownDeviceWithMismatchedKeyAndSelfBootstrapEnabled_ReadoptsCallerKey()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: true);

    var deviceId = Guid.NewGuid();
    var storedKeyPair = fixture.KeyProvider.GenerateKeyPair();
    _ = await fixture.Services.CreateTestDevice(
      fixture.TenantId,
      deviceId,
      Convert.ToBase64String(storedKeyPair.PublicKey));

    // A new keypair under the same device id, the state a dev machine lands in when its persisted
    // key is lost but the row survives.
    var callerKeyPair = fixture.KeyProvider.GenerateKeyPair();
    var callerPublicKeyBase64 = Convert.ToBase64String(callerKeyPair.PublicKey);
    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, fixture.TenantId),
      callerKeyPair.PrivateKey,
      callerPublicKeyBase64);

    var result = await fixture.Hub.AuthenticateAgent(signedDto);

    Assert.True(result.IsSuccess, result.Reason);

    var device = await fixture.AppDb.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    Assert.Equal(callerPublicKeyBase64, device.PublicKey);
    Assert.Equal(fixture.TenantId, device.TenantId);

    // The replacement must persist, so the next handshake verifies against the stored key alone.
    var secondHandshake = await fixture.Hub.AuthenticateAgent(signedDto);
    Assert.True(secondHandshake.IsSuccess, secondHandshake.Reason);

    var beatResult = await fixture.Hub.SendDeviceHeartbeat(CreateHeartbeatDto(deviceId));
    Assert.True(beatResult.IsSuccess, beatResult.Reason);
  }

  [Fact]
  public async Task AuthenticateAgent_KnownDeviceWithSelfBootstrapDisabled_UsesServerTenant()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: false);

    var deviceId = Guid.NewGuid();
    var keyPair = fixture.KeyProvider.GenerateKeyPair();
    var publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);
    _ = await fixture.Services.CreateTestDevice(fixture.TenantId, deviceId, publicKeyBase64);

    // The caller names a tenant that does not exist. The server must ignore it and use the
    // tenant the device is already enrolled under.
    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, Guid.NewGuid()),
      keyPair.PrivateKey,
      publicKeyBase64);

    var result = await fixture.Hub.AuthenticateAgent(signedDto);

    Assert.True(result.IsSuccess, result.Reason);

    var device = await fixture.AppDb.Devices
      .IgnoreQueryFilters()
      .FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    Assert.Equal(fixture.TenantId, device.TenantId);
  }

  [Fact]
  public async Task AuthenticateAgent_KnownDevice_DoesNotReplaceStoredKey()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: true);

    var deviceId = Guid.NewGuid();
    var keyPair = fixture.KeyProvider.GenerateKeyPair();
    var publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);
    _ = await fixture.Services.CreateTestDevice(fixture.TenantId, deviceId, publicKeyBase64);

    // The signature comes from the enrolled key, but the DTO embeds a different one. Verification
    // uses the stored key, so the handshake still succeeds. Embedding the stored key here would make
    // the assertion below compare it against itself, and adopting the caller-supplied key would pass.
    var otherKeyPair = fixture.KeyProvider.GenerateKeyPair();
    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, fixture.TenantId),
      keyPair.PrivateKey,
      Convert.ToBase64String(otherKeyPair.PublicKey));

    var result = await fixture.Hub.AuthenticateAgent(signedDto);

    Assert.True(result.IsSuccess, result.Reason);

    var device = await fixture.AppDb.Devices
      .IgnoreQueryFilters()
      .FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    Assert.Equal(publicKeyBase64, device.PublicKey);
  }

  [Fact]
  public async Task AuthenticateAgent_MismatchedKeyWithoutCallerKeyAndSelfBootstrapEnabled_IsRejected()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: true);

    var deviceId = Guid.NewGuid();
    var storedKeyPair = fixture.KeyProvider.GenerateKeyPair();
    var storedPublicKeyBase64 = Convert.ToBase64String(storedKeyPair.PublicKey);
    _ = await fixture.Services.CreateTestDevice(fixture.TenantId, deviceId, storedPublicKeyBase64);

    var callerKeyPair = fixture.KeyProvider.GenerateKeyPair();
    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, fixture.TenantId),
      callerKeyPair.PrivateKey);

    var result = await fixture.Hub.AuthenticateAgent(signedDto);

    Assert.False(result.IsSuccess);
    Assert.Equal("Signature verification failed.", result.Reason);

    var device = await fixture.AppDb.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    Assert.Equal(storedPublicKeyBase64, device.PublicKey);
  }

  [Fact]
  public async Task AuthenticateAgent_SelfBootstrapOnMultiTenantServer_NamingAnExistingTenant_IsRejected()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: true);

    // A second tenant makes the server multi-tenant, so naming the first tenant must not
    // bypass the single-tenant guard.
    _ = await fixture.Services.CreateTestTenant("Second Tenant");

    var deviceId = Guid.NewGuid();
    var keyPair = fixture.KeyProvider.GenerateKeyPair();
    var publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);
    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, fixture.TenantId),
      keyPair.PrivateKey,
      publicKeyBase64);

    var result = await fixture.Hub.AuthenticateAgent(signedDto);

    Assert.False(result.IsSuccess);
    Assert.Equal(
      "Self-bootstrap is only allowed on single-tenant servers. Use an installer key instead.",
      result.Reason);

    var exists = await fixture.AppDb.Devices
      .IgnoreQueryFilters()
      .AnyAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    Assert.False(exists);
  }

  [Fact]
  public async Task AuthenticateAgent_SelfBootstrapOnSingleTenantServer_CreatesDevice()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: true);

    var deviceId = Guid.NewGuid();
    var keyPair = fixture.KeyProvider.GenerateKeyPair();
    var publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);

    // The caller names a bogus tenant. The server must supply the real one.
    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, Guid.NewGuid()),
      keyPair.PrivateKey,
      publicKeyBase64);

    var result = await fixture.Hub.AuthenticateAgent(signedDto);

    Assert.True(result.IsSuccess, result.Reason);

    var device = await fixture.AppDb.Devices
      .IgnoreQueryFilters()
      .FirstOrDefaultAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    Assert.NotNull(device);
    Assert.Equal(fixture.TenantId, device.TenantId);
    Assert.Equal(publicKeyBase64, device.PublicKey);
  }

  [Fact]
  public async Task AuthenticateAgent_UnknownDeviceWithSelfBootstrapDisabled_IsRejected()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: false);

    var deviceId = Guid.NewGuid();
    var keyPair = fixture.KeyProvider.GenerateKeyPair();
    var publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);
    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, fixture.TenantId),
      keyPair.PrivateKey,
      publicKeyBase64);

    var result = await fixture.Hub.AuthenticateAgent(signedDto);

    Assert.False(result.IsSuccess);
    Assert.Equal("Unknown device.", result.Reason);

    var exists = await fixture.AppDb.Devices
      .IgnoreQueryFilters()
      .AnyAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    Assert.False(exists);
  }

  [Fact]
  public async Task SendDeviceHeartbeat_AfterTheHandshake_IsQueuedWithTheServerResolvedTenant()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: false);

    var deviceId = Guid.NewGuid();
    var keyPair = fixture.KeyProvider.GenerateKeyPair();
    var publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);
    _ = await fixture.Services.CreateTestDevice(fixture.TenantId, deviceId, publicKeyBase64);

    // The handshake names a tenant the device does not belong to, so the assertion below can only be
    // satisfied by the server's rewrite to the enrolled tenant. Naming fixture.TenantId here would let a
    // caller-supplied tenant flow straight through and still read as passing.
    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, Guid.NewGuid()),
      keyPair.PrivateKey,
      publicKeyBase64);
    var handshake = await fixture.Hub.AuthenticateAgent(signedDto);
    Assert.True(handshake.IsSuccess, handshake.Reason);

    var result = await fixture.Hub.SendDeviceHeartbeat(CreateHeartbeatDto(deviceId));

    Assert.True(result.IsSuccess, result.Reason);

    var batch = fixture.HeartbeatQueue.DequeueBatch(10);
    var item = Assert.Single(batch);
    Assert.Equal(fixture.TenantId, item.TenantId);
    Assert.Equal(fixture.Hub.Context.ConnectionId, item.ConnectionId);
  }

  [Fact]
  public async Task SendDeviceHeartbeat_LeavesTheStoredRowAloneUntilTheSinkDrains()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: false);

    var deviceId = Guid.NewGuid();
    var keyPair = fixture.KeyProvider.GenerateKeyPair();
    var publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);
    _ = await fixture.Services.CreateTestDevice(fixture.TenantId, deviceId, publicKeyBase64);

    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, fixture.TenantId),
      keyPair.PrivateKey,
      publicKeyBase64);
    _ = await fixture.Hub.AuthenticateAgent(signedDto);

    // The queued item's LastSeen is stamped by the hub from the app clock, which is frozen for the whole
    // test, so both DTOs would otherwise report identical values in every column this test compares and a
    // beat path that wrote the row again would go unnoticed. Advancing the clock makes the beat's stamp
    // strictly newer than the one the handshake stored.
    fixture.Clock.Advance(TimeSpan.FromMinutes(1));

    var before = await ReadRowAsync(fixture.AppDb, deviceId);

    _ = await fixture.Hub.SendDeviceHeartbeat(CreateHeartbeatDto(deviceId));

    var after = await ReadRowAsync(fixture.AppDb, deviceId);

    Assert.Equal(before, after);
    Assert.Equal(1, fixture.HeartbeatQueue.Count);
  }

  [Fact]
  public async Task SendDeviceHeartbeat_NamingAnotherDeviceThanTheConnectionAuthenticated_IsRejected()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: false);

    var authenticatedDeviceId = Guid.NewGuid();
    var otherDeviceId = Guid.NewGuid();
    var keyPair = fixture.KeyProvider.GenerateKeyPair();
    var publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);
    _ = await fixture.Services.CreateTestDevice(fixture.TenantId, authenticatedDeviceId, publicKeyBase64);
    _ = await fixture.Services.CreateTestDevice(fixture.TenantId, otherDeviceId, publicKeyBase64);

    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(authenticatedDeviceId, fixture.TenantId),
      keyPair.PrivateKey,
      publicKeyBase64);
    var handshake = await fixture.Hub.AuthenticateAgent(signedDto);

    // Without this, a handshake that never stored an identity would reach the missing-identity guard
    // below instead of the mismatch guard this test is named for.
    Assert.True(handshake.IsSuccess, handshake.Reason);

    var result = await fixture.Hub.SendDeviceHeartbeat(CreateHeartbeatDto(otherDeviceId));

    Assert.False(result.IsSuccess);

    // The other device's row still names the seed connection, so without the mismatch guard the
    // registry gate would reject with ConnectionSuperseded and a bare failure check would stay green.
    Assert.Equal(AgentHubRejectionReasons.DeviceMismatch, result.Reason);
    Assert.Equal(0, fixture.HeartbeatQueue.Count);
  }

  [Fact]
  public async Task SendDeviceHeartbeat_ReclaimsTheClaimWhenTheCacheIsStaleAgainstTheRow()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: false);

    var deviceId = Guid.NewGuid();
    var keyPair = fixture.KeyProvider.GenerateKeyPair();
    var publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);
    _ = await fixture.Services.CreateTestDevice(fixture.TenantId, deviceId, publicKeyBase64);

    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, fixture.TenantId),
      keyPair.PrivateKey,
      publicKeyBase64);
    var handshake = await fixture.Hub.AuthenticateAgent(signedDto);
    Assert.True(handshake.IsSuccess, handshake.Reason);

    var registry = fixture.Services.GetRequiredService<IDeviceConnectionRegistry>();
    var claim = await registry.GetConnectionId(deviceId, TestContext.Current.CancellationToken);
    Assert.True(claim.IsSuccess, "A completed handshake is supposed to leave a claim behind.");

    // Poison the cache with a stale owner while the row still names the live connection. The gate must
    // confirm against the row and re-assert, not refuse the live connection off a stale cache entry.
    await registry.Set(deviceId, "a-stale-owner", TestContext.Current.CancellationToken);

    var result = await fixture.Hub.SendDeviceHeartbeat(CreateHeartbeatDto(deviceId));

    Assert.True(result.IsSuccess, result.Reason);

    // It has to take the claim back rather than merely accept the beat, or every later beat pays the
    // reclaim again and the drain's own ownership check has nothing to compare against.
    var reclaimed = await registry.GetConnectionId(deviceId, TestContext.Current.CancellationToken);
    Assert.True(reclaimed.IsSuccess, reclaimed.Reason);
    Assert.Equal(claim.Value, reclaimed.Value);
    var pending = Assert.Single(fixture.HeartbeatQueue.DequeueBatch(10));
    Assert.Equal(claim.Value, pending.ConnectionId);
  }

  [Fact]
  public async Task SendDeviceHeartbeat_WhenASecondConnectionTakesTheDevice_IsRejected()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: false);

    var deviceId = Guid.NewGuid();
    var keyPair = fixture.KeyProvider.GenerateKeyPair();
    var publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);
    _ = await fixture.Services.CreateTestDevice(fixture.TenantId, deviceId, publicKeyBase64);

    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, fixture.TenantId),
      keyPair.PrivateKey,
      publicKeyBase64);
    var handshake = await fixture.Hub.AuthenticateAgent(signedDto);
    Assert.True(handshake.IsSuccess, handshake.Reason);

    var liveBeat = await fixture.Hub.SendDeviceHeartbeat(CreateHeartbeatDto(deviceId));
    Assert.True(liveBeat.IsSuccess, liveBeat.Reason);

    // A second agent with this device's identity takes the device the way a real takeover does,
    // through the row claim a handshake writes. The registry is a cache over that row now, so a
    // cache-only write would be the stale state the beat gate re-asserts through, not a takeover.
    // The connection that loses the claim keeps its authenticated identity until its own disconnect
    // runs, so this is the beat that would otherwise fold into the device's single pending slot and
    // have the drain reject it for naming a connection nobody owns any more.
    await fixture.Services.GetRequiredService<IDeviceManager>()
      .UpdateDevice(
        CreateDeviceDto(deviceId, fixture.TenantId),
        new DeviceConnectionContext(
          "the-second-connection",
          RemoteIpAddress: null,
          LastSeen: DateTimeOffset.UtcNow,
          IsOnline: true));

    var result = await fixture.Hub.SendDeviceHeartbeat(
      CreateHeartbeatDto(deviceId, "Beat From The Superseded Connection"));

    Assert.False(result.IsSuccess);
    Assert.Equal(AgentHubRejectionReasons.ConnectionSuperseded, result.Reason);

    // The live beat is still the one queued. Without the gate this assertion is the only thing that
    // distinguishes a refused beat from one that silently replaced the slot, because both leave one entry.
    var pending = Assert.Single(fixture.HeartbeatQueue.DequeueBatch(10));
    Assert.Equal("Heartbeat Device", pending.Dto.Name);
  }

  [Fact]
  public async Task SendDeviceHeartbeat_WhenConnectionNeverAuthenticated_IsRejected()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: false);

    var deviceId = Guid.NewGuid();
    var keyPair = fixture.KeyProvider.GenerateKeyPair();
    _ = await fixture.Services.CreateTestDevice(
      fixture.TenantId,
      deviceId,
      Convert.ToBase64String(keyPair.PublicKey));

    var result = await fixture.Hub.SendDeviceHeartbeat(CreateHeartbeatDto(deviceId));

    Assert.False(result.IsSuccess);
    Assert.Equal(0, fixture.HeartbeatQueue.Count);
  }

  [Fact]
  public async Task SendDeviceHeartbeat_WithoutDriveData_IsRejected()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: false);

    var deviceId = Guid.NewGuid();
    var keyPair = fixture.KeyProvider.GenerateKeyPair();
    var publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);
    _ = await fixture.Services.CreateTestDevice(fixture.TenantId, deviceId, publicKeyBase64);

    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, fixture.TenantId),
      keyPair.PrivateKey,
      publicKeyBase64);
    var handshake = await fixture.Hub.AuthenticateAgent(signedDto);
    Assert.True(handshake.IsSuccess, handshake.Reason);

    // The drain applies a whole batch in one pass and retries it once, so a beat it cannot apply throws
    // for every other device riding along. Nothing on the DTO can reach the database without the drain,
    // so refusing here is the only place the batch can be protected.
    var result = await fixture.Hub.SendDeviceHeartbeat(CreateHeartbeatDto(deviceId) with { Drives = null! });

    Assert.False(result.IsSuccess);
    Assert.Equal(AgentHubRejectionReasons.MalformedHeartbeat, result.Reason);
    Assert.Equal(0, fixture.HeartbeatQueue.Count);
  }

  [Fact]
  public async Task UpdateDeviceSigned_StillAuthenticatesAndReportsOnAFreshConnection()
  {
    await using var fixture = await HubFixture.Create(_testOutput, allowSelfBootstrap: false);

    var deviceId = Guid.NewGuid();
    var keyPair = fixture.KeyProvider.GenerateKeyPair();
    var publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);
    _ = await fixture.Services.CreateTestDevice(fixture.TenantId, deviceId, publicKeyBase64);

    var signedDto = fixture.KeyProvider.Sign(
      CreateDeviceDto(deviceId, fixture.TenantId),
      keyPair.PrivateKey,
      publicKeyBase64);

#pragma warning disable CS0618 // Deliberately exercising the obsolete combined call.
    var result = await fixture.Hub.UpdateDeviceSigned(signedDto);
#pragma warning restore CS0618

    Assert.True(result.IsSuccess, result.Reason);
    Assert.Equal(deviceId, result.Value.Id);

    // The shim shares the handshake's implementation, so a beat accepted afterwards proves the
    // identity was stored by the same code path rather than by a copy of it.
    var beatResult = await fixture.Hub.SendDeviceHeartbeat(CreateHeartbeatDto(deviceId));
    Assert.True(beatResult.IsSuccess, beatResult.Reason);
  }

  [Fact]
  public async Task UpdateDevice_IsNoLongerExposedOnTheHubContract()
  {
    var method = typeof(AgentHub).GetMethod(
      "UpdateDevice",
      [typeof(DeviceUpdateRequestDto)]);

    Assert.Null(method);
  }

  private static DeviceUpdateRequestDto CreateDeviceDto(Guid deviceId, Guid tenantId)
  {
    return new DeviceUpdateRequestDto(
      Name: "Test Device",
      AgentVersion: "1.0.0",
      CpuUtilization: 10,
      Id: deviceId,
      Is64Bit: true,
      OsArchitecture: System.Runtime.InteropServices.Architecture.X64,
      Platform: Libraries.Api.Contracts.Enums.SystemPlatform.Windows,
      ProcessorCount: 4,
      OsDescription: "Windows 10",
      TenantId: tenantId,
      TotalMemory: 8192,
      TotalStorage: 256000,
      UsedMemory: 4096,
      UsedStorage: 128000,
      CurrentUsers: ["TestUser"],
      MacAddresses: ["00:11:22:33:44:55"],
      LocalIpV4: "10.0.0.2",
      LocalIpV6: "fe80::2",
      Drives:
      [
        new Drive
        {
          Name = "C:",
          VolumeLabel = "System",
          TotalSize = 256000,
          FreeSpace = 128000
        }
      ],
      DnsHostName: "test-device");
  }

  private static AgentHeartbeatRequestDto CreateHeartbeatDto(Guid deviceId, string name = "Heartbeat Device")
  {
    // Every column the beat path owns differs from CreateDeviceDto, because a beat that started writing
    // the row again is only observable in a column the two builders disagree on. Sharing a value here
    // silently drops that column from the coverage of the test below.
    return new AgentHeartbeatRequestDto(
      Name: name,
      AgentVersion: "9.9.9",
      CpuUtilization: 77,
      Id: deviceId,
      Is64Bit: false,
      OsArchitecture: System.Runtime.InteropServices.Architecture.Arm64,
      Platform: Libraries.Api.Contracts.Enums.SystemPlatform.Linux,
      ProcessorCount: 16,
      OsDescription: "Ubuntu 24.04",
      TotalMemory: 32768,
      TotalStorage: 1024000,
      UsedMemory: 1024,
      UsedStorage: 512000,
      CurrentUsers: ["BeatUser"],
      MacAddresses: ["AA:BB:CC:DD:EE:FF"],
      LocalIpV4: "10.9.9.9",
      LocalIpV6: "fe80::9",
      Drives:
      [
        new Drive
        {
          Name = "D:",
          VolumeLabel = "Data",
          TotalSize = 1024000,
          FreeSpace = 512000
        }
      ],
      DnsHostName: "beat-device");
  }

  private static async Task<object> ReadRowAsync(AppDb appDb, Guid deviceId)
  {
    // Reads the row rather than a projection so coverage cannot rot: a column added to the beat DTO is
    // compared the moment Device owns it, with nothing left to remember to add here. Collections are
    // flattened to strings because the before and after values are two separate reads, and the array
    // members of an anonymous type compare by reference rather than by content.
    var row = await appDb.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.Id == deviceId)
      .FirstAsync(TestContext.Current.CancellationToken);

    return new
    {
      row.LastSeen,
      row.Name,
      row.CpuUtilization,
      row.IsOnline,
      row.ConnectionId,
      row.AgentVersion,
      row.DnsHostName,
      row.UsedMemory,
      row.UsedStorage,
      row.LocalIpV4,
      row.OsDescription,
      row.Is64Bit,
      row.OsArchitecture,
      row.Platform,
      row.ProcessorCount,
      row.TotalMemory,
      row.TotalStorage,
      row.LocalIpV6,
      CurrentUsers = string.Join("|", row.CurrentUsers ?? []),
      MacAddresses = string.Join("|", row.MacAddresses ?? []),
      Drives = string.Join(
        "|",
        row.Drives.Select(x => $"{x.Name}:{x.VolumeLabel}:{x.TotalSize}:{x.FreeSpace}"))
    };
  }

  private sealed class HubFixture : IAsyncDisposable
  {
    private readonly IServiceScope _scope;
    private readonly TestApp _testApp;

    private HubFixture(TestApp testApp, IServiceScope scope, AgentHub hub, Guid tenantId)
    {
      _testApp = testApp;
      _scope = scope;
      Hub = hub;
      TenantId = tenantId;
    }

    public AppDb AppDb { get; private init; } = default!;

    /// <summary>
    ///   The app-wide clock. Tests advance it when they need a value that must differ from one an earlier
    ///   call stamped, since the clock is frozen at the moment the fixture is created.
    /// </summary>
    public FakeTimeProvider Clock => _testApp.TimeProvider;

    public AgentHeartbeatQueue HeartbeatQueue { get; private init; } = default!;
    public AgentHub Hub { get; }
    public Ed25519KeyProvider KeyProvider { get; private init; } = default!;
    public IServiceProvider Services => _scope.ServiceProvider;
    public Guid TenantId { get; }

    public static async Task<HubFixture> Create(
      ITestOutputHelper testOutput,
      bool allowSelfBootstrap)
    {
      var extraConfig = new Dictionary<string, string?>
      {
        ["DeveloperOptions:AllowAgentsToSelfBootstrap"] = allowSelfBootstrap.ToString()
      };

      var testApp = await TestAppBuilder.CreateTestApp(
        testOutput,
        extraConfiguration: extraConfig);
      var scope = testApp.Services.CreateScope();
      var services = scope.ServiceProvider;

      var tenant = await services.CreateTestTenant();
      var appDb = services.GetRequiredService<AppDb>();
      var keyProvider = new Ed25519KeyProvider(
        services.GetRequiredService<TimeProvider>(),
        NullLogger<Ed25519KeyProvider>.Instance);

      var viewerHub = new Mock<IHubContext<ViewerHub, IViewerHubClient>>();
      var viewerClients = new Mock<IHubClients<IViewerHubClient>>();
      viewerClients
        .Setup(x => x.Group(It.IsAny<string>()))
        .Returns(new Mock<IViewerHubClient>().Object);
      viewerHub.SetupGet(x => x.Clients).Returns(viewerClients.Object);
      var hubStreamStore = new Mock<IHubStreamStore>();
      var agentVersionProvider = new Mock<IAgentVersionProvider>();
      agentVersionProvider
        .Setup(x => x.TryGetAgentVersion(It.IsAny<CancellationToken>()))
        .ReturnsAsync(new HttpResult<Version>(new Version(0, 0, 0)));

      var heartbeatQueue = new AgentHeartbeatQueue();

      var hub = new AgentHub(
        appDb,
        services.GetRequiredService<TimeProvider>(),
        viewerHub.Object,
        services.GetRequiredService<IDeviceManager>(),
        services.GetRequiredService<IDeviceConnectionRegistry>(),
        hubStreamStore.Object,
        agentVersionProvider.Object,
        services.GetRequiredService<IOptions<AppOptions>>(),
        Microsoft.Extensions.Options.Options.Create(new DeveloperOptions
        {
          AllowAgentsToSelfBootstrap = allowSelfBootstrap
        }),
        services.GetRequiredService<IOptions<ServerLifecycleOptions>>(),
        keyProvider,
        heartbeatQueue,
        Mock.Of<IScriptCatchUpService>(),
        services.GetRequiredService<ILogger<AgentHub>>());
      hub.Context = new TestHubCallerContext();
      hub.Clients = new Mock<IHubCallerClients<IAgentHubClient>>().Object;

      return new HubFixture(testApp, scope, hub, tenant.Id)
      {
        AppDb = appDb,
        HeartbeatQueue = heartbeatQueue,
        KeyProvider = keyProvider
      };
    }

    public async ValueTask DisposeAsync()
    {
      _scope.Dispose();
      await _testApp.DisposeAsync();
    }
  }
  private sealed class TestHubCallerContext : HubCallerContext
  {
    private readonly CancellationTokenSource _connectionAborted = new();

    public override CancellationToken ConnectionAborted => _connectionAborted.Token;
    public override string ConnectionId { get; } = Guid.NewGuid().ToString();
    public override IFeatureCollection Features { get; } = new FeatureCollection();
    public override IDictionary<object, object?> Items { get; } =
      new Dictionary<object, object?>();
    public override ClaimsPrincipal User { get; } = new();
    public override string? UserIdentifier => null;

    public override void Abort()
    {
      _connectionAborted.Cancel();
    }
  }
}
