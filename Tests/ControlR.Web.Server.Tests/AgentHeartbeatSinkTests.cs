using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Libraries.Shared.Services.Encryption;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Hubs;
using ControlR.Web.Server.Services.DeviceManagement;
using ControlR.Web.Server.Services.AgentHeartbeat;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Runtime.InteropServices;

namespace ControlR.Web.Server.Tests;

/// <summary>
///   Pins what the beat writer is responsible for. The sink is the only path from an agent beat to the
///   <c>Device</c> row, so these cover coalescing, the connection gate that keeps a stale beat from
///   resurrecting a device, and the columns the agent must never own.
/// </summary>
public class AgentHeartbeatSinkTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task Drain_AppliesEveryBeatForADeviceAndEndsOnTheNewest()
  {
    await using var fixture = await SinkFixture.Create(_testOutput);
    var deviceId = await fixture.CreateDeviceAsync();
    var connectionId = await fixture.ClaimConnectionAsync(deviceId);

    fixture.Queue.TryEnqueue(fixture.CreateItem(deviceId, connectionId, name: "first"));
    fixture.Queue.TryEnqueue(fixture.CreateItem(deviceId, connectionId, name: "second"));
    Assert.Equal(2, fixture.Queue.Count);

    await fixture.Sink.Flush(TestContext.Current.CancellationToken);

    var device = await fixture.ReadDeviceAsync(deviceId);
    Assert.Equal("second", device.Name);
  }

  [Fact]
  public async Task Drain_BroadcastsOnlyWhatABeatActuallyChanged()
  {
    await using var fixture = await SinkFixture.Create(_testOutput);
    var deviceId = await fixture.CreateDeviceAsync();
    var connectionId = await fixture.ClaimConnectionAsync(deviceId);

    var item = fixture.CreateItem(deviceId, connectionId, name: "Reported Name");
    fixture.Queue.TryEnqueue(item);
    await fixture.Sink.Flush(TestContext.Current.CancellationToken);
    Assert.Single(fixture.Broadcasts);

    // Same values, so the second drain has nothing to write and nothing to announce. Viewers render this
    // group as live CPU, memory, and disk, so a push behind every beat at fleet scale is what the content
    // comparison in DevicePropertyWriter exists to prevent.
    fixture.Queue.TryEnqueue(item);
    await fixture.Sink.Flush(TestContext.Current.CancellationToken);
    Assert.Single(fixture.Broadcasts);
  }

  [Fact]
  public async Task Drain_DropsOnlyTheDeviceWhoseTenantDisagrees()
  {
    await using var fixture = await SinkFixture.Create(_testOutput);
    var goodDeviceId = await fixture.CreateDeviceAsync();
    var badDeviceId = await fixture.CreateDeviceAsync();
    var goodConnection = await fixture.ClaimConnectionAsync(goodDeviceId);
    var badConnection = await fixture.ClaimConnectionAsync(badDeviceId);

    fixture.Queue.TryEnqueue(fixture.CreateItem(goodDeviceId, goodConnection, name: "kept"));
    fixture.Queue.TryEnqueue(
      fixture.CreateItem(badDeviceId, badConnection, name: "rejected", tenantId: Guid.NewGuid()));

    await fixture.Sink.Flush(TestContext.Current.CancellationToken);

    Assert.Equal("kept", (await fixture.ReadDeviceAsync(goodDeviceId)).Name);
    Assert.NotEqual("rejected", (await fixture.ReadDeviceAsync(badDeviceId)).Name);
  }

  [Fact]
  public async Task Drain_LeavesColumnsTheAgentDoesNotOwnAlone()
  {
    await using var fixture = await SinkFixture.Create(_testOutput);
    var deviceId = await fixture.CreateDeviceAsync();
    var connectionId = await fixture.ClaimConnectionAsync(deviceId);

    const string storedPublicKey = "stored-public-key";
    await fixture.ApplyAdminEditAsync(deviceId, alias: "Lab laptop", publicKey: storedPublicKey);

    fixture.Queue.TryEnqueue(fixture.CreateItem(deviceId, connectionId, name: "Reported Name"));

    await fixture.Sink.Flush(TestContext.Current.CancellationToken);

    var device = await fixture.ReadDeviceAsync(deviceId);

    // The beat carries its own name, so the two admin assertions below are only meaningful alongside this
    // one. Without it, a drain that wrote nothing at all would satisfy all three.
    Assert.Equal("Reported Name", device.Name);
    Assert.Equal("Lab laptop", device.Alias);
    Assert.Equal(storedPublicKey, device.PublicKey);

    // The other side of the broadcast gate.
    var broadcast = Assert.Single(fixture.Broadcasts);
    Assert.True(broadcast.IsOnline);
  }

  [Fact]
  public async Task Drain_RestoresADeviceWronglyStoredOffline()
  {
    await using var fixture = await SinkFixture.Create(_testOutput);
    var deviceId = await fixture.CreateDeviceAsync();
    var connectionId = await fixture.ClaimConnectionAsync(deviceId);

    // The connection still names the beat, so only the flag is wrong. Anything outside the beat path
    // can store this shape, and a beat arriving on the live connection is the proof that it is wrong.
    await fixture.ApplyAdminEditAsync(deviceId, isOnline: false, connectionId: connectionId);

    fixture.Queue.TryEnqueue(fixture.CreateItem(deviceId, connectionId));

    await fixture.Sink.Flush(TestContext.Current.CancellationToken);

    var device = await fixture.ReadDeviceAsync(deviceId);
    Assert.True(device.IsOnline);
    Assert.Equal(connectionId, device.ConnectionId);
    Assert.Single(fixture.Broadcasts);
  }

  [Fact]
  public async Task Drain_RestoresTheConnectionTheBeatArrivedOn()
  {
    await using var fixture = await SinkFixture.Create(_testOutput);
    var deviceId = await fixture.CreateDeviceAsync();
    var connectionId = await fixture.ClaimConnectionAsync(deviceId);

    // Every beat re-asserts the connection it arrived on, the way the signed update did before batching.
    await fixture.ApplyAdminEditAsync(deviceId, isOnline: true, connectionId: "a-different-connection");

    fixture.Queue.TryEnqueue(fixture.CreateItem(deviceId, connectionId));

    await fixture.Sink.Flush(TestContext.Current.CancellationToken);

    Assert.Equal(connectionId, (await fixture.ReadDeviceAsync(deviceId)).ConnectionId);
    Assert.Single(fixture.Broadcasts);
  }

  [Fact]
  public async Task Drain_SkipsABeatOlderThanTheLastEventTheRowRecorded()
  {
    await using var fixture = await SinkFixture.Create(_testOutput);
    var deviceId = await fixture.CreateDeviceAsync();
    var connectionId = await fixture.ClaimConnectionAsync(deviceId);

    // Batching lets a beat drain after the disconnect that followed it. The disconnect stamps a later
    // LastSeen, so the queued beat is older than what the row already knows and must not undo it.
    var stale = fixture.CreateItem(deviceId, connectionId, name: "stale");
    await fixture.ApplyAdminEditAsync(
      deviceId,
      isOnline: false,
      connectionId: string.Empty,
      lastSeen: stale.LastSeen.AddMinutes(1));

    fixture.Queue.TryEnqueue(stale);

    await fixture.Sink.Flush(TestContext.Current.CancellationToken);

    var device = await fixture.ReadDeviceAsync(deviceId);
    Assert.NotEqual("stale", device.Name);
    Assert.False(device.IsOnline);
    Assert.Empty(fixture.Broadcasts);
  }

  [Fact]
  public async Task Drain_WhenInstallerKeyRevocationRequiresUninstall_DoesNotRestoreDeviceOnline()
  {
    await using var fixture = await SinkFixture.Create(_testOutput);
    var deviceId = await fixture.CreateDeviceAsync();
    var connectionId = await fixture.ClaimConnectionAsync(deviceId);
    await fixture.RevokeInstallerKeyForDeviceAsync(deviceId);
    await fixture.ApplyAdminEditAsync(deviceId, isOnline: false, connectionId: string.Empty);

    fixture.Queue.TryEnqueue(fixture.CreateItem(deviceId, connectionId));
    await fixture.Sink.Flush(TestContext.Current.CancellationToken);

    var device = await fixture.ReadDeviceAsync(deviceId);
    Assert.False(device.IsOnline);
    Assert.Empty(device.ConnectionId);
    Assert.Empty(fixture.Broadcasts);
  }

  [Fact]
  public async Task Drain_WritesADriveChangeEvenWhenNothingElseMoved()
  {
    await using var fixture = await SinkFixture.Create(_testOutput);
    var deviceId = await fixture.CreateDeviceAsync();
    var connectionId = await fixture.ClaimConnectionAsync(deviceId);

    // Bring the row to exactly what a beat reports, so the drive column is the only thing left to move.
    fixture.Queue.TryEnqueue(fixture.CreateItem(deviceId, connectionId, name: "Reported Name"));
    await fixture.Sink.Flush(TestContext.Current.CancellationToken);
    var storedLastSeen = (await fixture.ReadDeviceAsync(deviceId)).LastSeen;

    await fixture.ApplyAdminEditAsync(
      deviceId,
      drives: [new Drive { Name = "D:", VolumeLabel = "Data", TotalSize = 1, FreeSpace = 1 }]);

    // Same LastSeen and identical scalars, so the Device entry is only Modified if replacing the owned
    // collection marks its owner. If it does not, the drain finds nothing Modified and returns before the
    // save, leaving this row holding the D: drive the beat came to replace.
    fixture.Queue.TryEnqueue(
      fixture.CreateItem(deviceId, connectionId, name: "Reported Name", lastSeen: storedLastSeen));
    var broadcastsBefore = fixture.Broadcasts.Count;

    await fixture.Sink.Flush(TestContext.Current.CancellationToken);

    var drive = Assert.Single((await fixture.ReadDeviceAsync(deviceId)).Drives);
    Assert.Equal("C:", drive.Name);
    Assert.Equal(broadcastsBefore + 1, fixture.Broadcasts.Count);
  }

  [Fact]
  public async Task Drain_WritesTheEnqueueTimeNotTheDrainTime()
  {
    await using var fixture = await SinkFixture.Create(_testOutput);
    var deviceId = await fixture.CreateDeviceAsync();
    var connectionId = await fixture.ClaimConnectionAsync(deviceId);

    // The queue can hold an item for a whole coalesce window. Timestamping at the write would make
    // queue depth look like agent silence. The stored value has to start behind the beat, because a
    // beat only ever moves LastSeen forward.
    var enqueuedAt = DateTimeOffset.UtcNow.AddMinutes(-7);
    await fixture.ApplyAdminEditAsync(deviceId, lastSeen: enqueuedAt.AddMinutes(-23));
    fixture.Queue.TryEnqueue(fixture.CreateItem(deviceId, connectionId, lastSeen: enqueuedAt));

    await fixture.Sink.Flush(TestContext.Current.CancellationToken);

    var device = await fixture.ReadDeviceAsync(deviceId);
    Assert.Equal(enqueuedAt, device.LastSeen);
  }

  private sealed class SinkFixture : IAsyncDisposable
  {
    private readonly IServiceScope _scope;
    private readonly TestApp _testApp;

    private SinkFixture(TestApp testApp, IServiceScope scope, AppDb db)
    {
      _testApp = testApp;
      _scope = scope;
      Db = db;
    }

    /// <summary>
    ///   Everything the drain pushed to a viewer group. The database read alone cannot tell a beat that
    ///   was correctly withheld from one that was broadcast for a device no longer online.
    /// </summary>
    public List<InternalDtos.DeviceResponseDto> Broadcasts { get; private init; } = [];
    public AppDb Db { get; }
    public AgentHeartbeatQueue Queue { get; private init; } = default!;
    public AgentHeartbeatSink Sink { get; private init; } = default!;
    public Guid TenantId { get; private init; } = default!;

    public static async Task<SinkFixture> Create(ITestOutputHelper testOutput)
    {
      var testApp = await TestAppBuilder.CreateTestApp(testOutput);
      var scope = testApp.Services.CreateScope();
      var services = scope.ServiceProvider;
      var tenant = await services.CreateTestTenant();

      var broadcasts = new List<InternalDtos.DeviceResponseDto>();
      var viewerClient = new Mock<IViewerHubClient>();
      viewerClient
        .Setup(x => x.ReceiveDeviceUpdate(It.IsAny<InternalDtos.DeviceResponseDto>()))
        .Callback<InternalDtos.DeviceResponseDto>(broadcasts.Add);
      var viewerClients = new Mock<IHubClients<IViewerHubClient>>();
      viewerClients
        .Setup(x => x.Group(It.IsAny<string>()))
        .Returns(viewerClient.Object);
      var viewerHub = new Mock<IHubContext<ViewerHub, IViewerHubClient>>();
      viewerHub.SetupGet(x => x.Clients).Returns(viewerClients.Object);

      var queue = new AgentHeartbeatQueue();
      var sink = new AgentHeartbeatSink(
        queue,
        services.GetRequiredService<IDbContextFactory<AppDb>>(),
        viewerHub.Object,
        services.GetRequiredService<IServiceScopeFactory>(),
        services.GetRequiredService<TimeProvider>(),
        NullLogger<AgentHeartbeatSink>.Instance);

      return new SinkFixture(testApp, scope, services.GetRequiredService<AppDb>())
      {
        Broadcasts = broadcasts,
        Queue = queue,
        Sink = sink,
        TenantId = tenant.Id
      };
    }

    public async Task ApplyAdminEditAsync(
      Guid deviceId,
      string? alias = null,
      string? publicKey = null,
      bool? isOnline = null,
      string? connectionId = null,
      DateTimeOffset? lastSeen = null,
      List<Drive>? drives = null)
    {
      var device = await Db.Devices.IgnoreQueryFilters().FirstAsync(
        x => x.Id == deviceId,
        TestContext.Current.CancellationToken);

      if (alias is not null)
      {
        device.Alias = alias;
      }

      if (publicKey is not null)
      {
        device.PublicKey = publicKey;
      }

      if (lastSeen is { } seen)
      {
        device.LastSeen = seen;
      }

      if (isOnline is { } online)
      {
        device.IsOnline = online;
      }

      if (connectionId is not null)
      {
        device.ConnectionId = connectionId;
      }

      if (drives is not null)
      {
        device.Drives = drives;
      }

      await Db.SaveChangesAsync(TestContext.Current.CancellationToken);
      Db.Entry(device).State = EntityState.Detached;
    }

    public async Task<string> ClaimConnectionAsync(Guid deviceId, string? connectionId = null)
    {
      connectionId ??= Guid.NewGuid().ToString();

      // The handshake owns both halves of the claim, so a fixture that sets only the registry leaves the
      // row naming a different connection than the drain compares against.
      await _scope.ServiceProvider.GetRequiredService<IDeviceConnectionRegistry>()
        .Set(deviceId, connectionId);
      await ApplyAdminEditAsync(deviceId, isOnline: true, connectionId: connectionId);

      return connectionId;
    }

    public async Task<Guid> CreateDeviceAsync()
    {
      var deviceId = Guid.NewGuid();
      var keyProvider = new Ed25519KeyProvider(
        TimeProvider.System,
        NullLogger<Ed25519KeyProvider>.Instance);
      var keyPair = keyProvider.GenerateKeyPair();
      _ = await _scope.ServiceProvider.CreateTestDevice(
        TenantId,
        deviceId,
        Convert.ToBase64String(keyPair.PublicKey));
      return deviceId;
    }

    public AgentHeartbeatBatchItem CreateItem(
      Guid deviceId,
      string connectionId,
      string name = "Test Device",
      Guid? tenantId = null,
      DateTimeOffset? lastSeen = null)
    {
      return new AgentHeartbeatBatchItem(
        new DeviceUpdateRequestDto(
          Name: name,
          AgentVersion: "1.0.0",
          CpuUtilization: 10,
          Id: deviceId,
          // The sink compares the batch item's tenant, which the handshake resolved. This field on the
          // DTO is only read by the registration path.
          TenantId: tenantId ?? TenantId,
          Is64Bit: true,
          OsArchitecture: Architecture.X64,
          Platform: Libraries.Api.Contracts.Enums.SystemPlatform.Windows,
          ProcessorCount: 4,
          OsDescription: "Windows 10",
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
          DnsHostName: "test-device"),
        tenantId ?? TenantId,
        connectionId,
        lastSeen ?? DateTimeOffset.UtcNow);
    }

    public async ValueTask DisposeAsync()
    {
      _scope.Dispose();
      await _testApp.DisposeAsync();
    }

    public async Task<Device> ReadDeviceAsync(Guid deviceId)
    {
      await using var db = await _scope.ServiceProvider
        .GetRequiredService<IDbContextFactory<AppDb>>()
        .CreateDbContextAsync(TestContext.Current.CancellationToken);

      return await db.Devices
        .IgnoreQueryFilters()
        .AsNoTracking()
        .FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    }

    public async Task RevokeInstallerKeyForDeviceAsync(Guid deviceId)
    {
      var device = await Db.Devices.IgnoreQueryFilters().FirstAsync(
        x => x.Id == deviceId,
        TestContext.Current.CancellationToken);
      var key = new AgentInstallerKey
      {
        TenantId = TenantId,
        CreatorId = deviceId,
        CreatorKind = InstallerKeyCreatorKind.User,
        HashedKey = "test-key",
        KeyType = InstallerKeyType.Persistent,
        RevokedAt = DateTimeOffset.UtcNow,
        RevokedReason = InstallerKeyRevokedReason.Compromised
      };

      Db.AgentInstallerKeys.Add(key);
      device.AgentInstallerKeyId = key.Id;
      await Db.SaveChangesAsync(TestContext.Current.CancellationToken);
      Db.Entry(device).State = EntityState.Detached;
    }

  }
}
