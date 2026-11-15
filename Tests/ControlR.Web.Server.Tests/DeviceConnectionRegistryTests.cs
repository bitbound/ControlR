using ControlR.Web.Server.Services.DeviceManagement;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

public class DeviceConnectionRegistryTests
{
  [Fact]
  public async Task GetConnectionId_UnknownDevice_ReturnsFailure()
  {
    var cancellationToken = TestContext.Current.CancellationToken;
    var (registry, _) = CreateRegistry();

    var result = await registry.GetConnectionId(Guid.NewGuid(), cancellationToken);

    Assert.False(result.IsSuccess);
  }

  [Fact]
  public async Task GetConnectionId_WhenCacheIsCold_ReadsTheRowOnceAndThenServesFromCache()
  {
    var cancellationToken = TestContext.Current.CancellationToken;
    var deviceId = Guid.NewGuid();
    var (registry, source) = CreateRegistry();
    source.ConnectionId = "conn-row";

    var first = await registry.GetConnectionId(deviceId, cancellationToken);
    var second = await registry.GetConnectionId(deviceId, cancellationToken);

    Assert.True(first.IsSuccess);
    Assert.Equal("conn-row", first.Value);
    Assert.Equal("conn-row", second.Value);
    Assert.Equal(1, source.ReadCount);
  }

  [Fact]
  public async Task GetRowConnectionId_BypassesTheCacheAndLeavesItIntact()
  {
    var cancellationToken = TestContext.Current.CancellationToken;
    var deviceId = Guid.NewGuid();
    var (registry, source) = CreateRegistry();
    await registry.Set(deviceId, "conn-cached", cancellationToken);
    source.ConnectionId = "conn-row";

    var rowResult = await registry.GetRowConnectionId(deviceId, cancellationToken);
    var cachedResult = await registry.GetConnectionId(deviceId, cancellationToken);

    Assert.True(rowResult.IsSuccess);
    Assert.Equal("conn-row", rowResult.Value);
    Assert.True(cachedResult.IsSuccess);
    Assert.Equal("conn-cached", cachedResult.Value);

    // One read, for the row bypass. The cached read that follows must be served from the entry
    // Set wrote, or the bypass would have evicted it.
    Assert.Equal(1, source.ReadCount);
  }

  [Fact]
  public async Task Remove_DoesNotEvictEntryOfNewerConnection()
  {
    var cancellationToken = TestContext.Current.CancellationToken;
    var deviceId = Guid.NewGuid();
    var (registry, _) = CreateRegistry();
    await registry.Set(deviceId, "conn-new", cancellationToken);
    await registry.Remove(deviceId, "conn-old", cancellationToken);

    var result = await registry.GetConnectionId(deviceId, cancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("conn-new", result.Value);
  }

  [Fact]
  public async Task Remove_EvictsMatchingConnection()
  {
    var cancellationToken = TestContext.Current.CancellationToken;
    var deviceId = Guid.NewGuid();
    var (registry, _) = CreateRegistry();
    await registry.Set(deviceId, "conn-1", cancellationToken);

    await registry.Remove(deviceId, "conn-1", cancellationToken);

    var result = await registry.GetConnectionId(deviceId, cancellationToken);

    Assert.False(result.IsSuccess);
  }

  [Fact]
  public async Task Set_MakesConnectionIdResolvable()
  {
    var cancellationToken = TestContext.Current.CancellationToken;
    var deviceId = Guid.NewGuid();
    var (registry, _) = CreateRegistry();

    await registry.Set(deviceId, "conn-1", cancellationToken);

    var result = await registry.GetConnectionId(deviceId, cancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("conn-1", result.Value);
  }

  private static (HybridCacheDeviceConnectionRegistry Registry, FakeConnectionSource Source) CreateRegistry()
  {
    var services = new ServiceCollection();
    services.AddHybridCache();
    var provider = services.BuildServiceProvider();
    var source = new FakeConnectionSource();
    var registry = new HybridCacheDeviceConnectionRegistry(
      provider.GetRequiredService<HybridCache>(),
      source);

    return (registry, source);
  }

  private sealed class FakeConnectionSource : IDeviceConnectionSource
  {
    public string? ConnectionId { get; set; }

    public int ReadCount { get; private set; }

    public Task<string?> GetCurrentConnectionId(Guid deviceId, CancellationToken cancellationToken)
    {
      ReadCount++;
      return Task.FromResult(ConnectionId);
    }
  }
}
