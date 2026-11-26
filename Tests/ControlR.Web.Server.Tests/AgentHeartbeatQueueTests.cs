using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Web.Server.Services.AgentHeartbeat;
using System.Runtime.InteropServices;

namespace ControlR.Web.Server.Tests;

/// <summary>
///   Pins the two signals an operator has about beat loss. Both branches here are the only thing standing
///   between a stuck drain and unbounded memory, and neither is reachable through the sink tests, which
///   all use the default capacity.
/// </summary>
public class AgentHeartbeatQueueTests
{
  [Fact]
  public void DequeueBatch_StopsAtTheRequestedCountAndLeavesTheRest()
  {
    var queue = new AgentHeartbeatQueue();
    var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };

    foreach (var id in ids)
    {
      Assert.True(queue.TryEnqueue(CreateItem(id)));
    }

    var batch = queue.DequeueBatch(2);
    Assert.Equal(2, batch.Count);
    Assert.Equal(1, queue.Count);

    // Arrival order, because the drain applies beats as a sequence and the newest one has to land last.
    Assert.Equal(ids.Take(2), batch.Select(x => x.Dto.Id));
    Assert.Equal(ids[2], Assert.Single(queue.DequeueBatch(10)).Dto.Id);
    Assert.Equal(0, queue.Count);
  }

  [Fact]
  public void TryEnqueue_AtCapacity_DropsTheBeatAndCountsIt()
  {
    var queue = new AgentHeartbeatQueue(capacity: 2);
    var kept = new[] { Guid.NewGuid(), Guid.NewGuid() };
    var dropped = Guid.NewGuid();

    Assert.True(queue.TryEnqueue(CreateItem(kept[0])));
    Assert.True(queue.TryEnqueue(CreateItem(kept[1])));
    Assert.False(queue.TryEnqueue(CreateItem(dropped)));

    // The agent reads the hub's answer as an acknowledgement, so this counter is also the only record that
    // the beat vanished. Off-by-one here either keeps beats the cap exists to shed or discards ones it holds.
    Assert.Equal(2, queue.Count);
    Assert.Equal(1, queue.DroppedCount);

    // Enumeration order is arrival order, so the two kept beats come back in the order they went in.
    var pendingIds = queue.DequeueBatch(10).Select(x => x.Dto.Id).ToList();
    Assert.Equal(kept, pendingIds);
    Assert.DoesNotContain(dropped, pendingIds);
  }

  [Fact]
  public void TryEnqueue_TwoBeatsForOneDevice_KeepsBothInArrivalOrder()
  {
    var queue = new AgentHeartbeatQueue(capacity: 2);
    var deviceId = Guid.NewGuid();

    Assert.True(queue.TryEnqueue(CreateItem(deviceId, name: "first")));
    Assert.True(queue.TryEnqueue(CreateItem(deviceId, name: "second")));

    // Nothing is folded away. The drain applies both in order, so the row ends on the newest one and
    // the batch still costs a single round trip.
    Assert.Equal(2, queue.Count);
    Assert.Equal(0, queue.DroppedCount);
    Assert.Equal(["first", "second"], queue.DequeueBatch(10).Select(x => x.Dto.Name));
  }

  private static AgentHeartbeatBatchItem CreateItem(Guid deviceId, string name = "Test Device")
  {
    var dto = new DeviceUpdateRequestDto(
      Name: name,
      AgentVersion: "1.0.0",
      CpuUtilization: 10,
      Id: deviceId,
      // A beat's tenant is resolved by the handshake, so the value the report carries is never read here.
      TenantId: Guid.Empty,
      Is64Bit: true,
      OsArchitecture: Architecture.X64,
      Platform: SystemPlatform.Windows,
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
      Drives: [new Drive { Name = "C:", VolumeLabel = "System", TotalSize = 256000, FreeSpace = 128000 }],
      DnsHostName: "test-device");

    return new AgentHeartbeatBatchItem(dto, Guid.NewGuid(), "test-connection", DateTimeOffset.UtcNow);
  }
}
