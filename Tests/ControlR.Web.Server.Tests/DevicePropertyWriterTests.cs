using System.Runtime.InteropServices;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.DeviceManagement;

namespace ControlR.Web.Server.Tests;

/// <summary>
///   Pins the writer's allow-list. A payload field reaches a column only through a line in the writer,
///   so these run against a plain entity with no database behind it.
/// </summary>
public class DevicePropertyWriterTests
{
  private static readonly Guid _incomingDeviceId = new("22222222-2222-2222-2222-222222222222");
  private static readonly Guid _incomingTenantId = new("55555555-5555-5555-5555-555555555555");

  /// <summary>
  ///   Payload fields another code path owns. The row key is set at creation, and the tenant is assigned
  ///   only after DeviceManager checks who the device belongs to.
  /// </summary>
  private static readonly string[] _ownedElsewhere =
  [
    nameof(DeviceUpdateRequestDto.Id),
    nameof(DeviceUpdateRequestDto.TenantId)
  ];
  private static readonly Guid _storedDeviceId = new("11111111-1111-1111-1111-111111111111");
  private static readonly Guid _storedTenantId = new("66666666-6666-6666-6666-666666666666");

  [Fact]
  public void ApplyDto_KeepsStoredDrivesWhenTheIncomingListIsUnusable()
  {
    // A machine always has a volume, so a missing list or one that is all holes means the
    // enumeration failed. The stored list has to survive instead of a device with no storage.
    AssertDrivesSurvive(UpdateDto() with { Drives = null! });
    AssertDrivesSurvive(UpdateDto() with { Drives = [null!, null!] });
  }

  [Fact]
  public void ApplyDto_KeepsStoredValuesWhenTheIncomingFieldsAreNull()
  {
    var stored = StoredDevice();
    var device = StoredDevice();

    // MessagePack keys by property name, so a field an agent omits arrives as null. Every null has to
    // land here without a write.
    DevicePropertyWriter.ApplyDto(
      device,
      UpdateDto() with { Name = null!, CurrentUsers = null!, MacAddresses = null!, MachineUuid = null!, MachineUuidSource = null! });

    Assert.Equal(stored.Name, device.Name);
    Assert.Equal(stored.CurrentUsers, device.CurrentUsers);
    Assert.Equal(stored.MacAddresses, device.MacAddresses);
    Assert.Equal(stored.MachineUuid, device.MachineUuid);
    Assert.Equal(stored.MachineUuidSource, device.MachineUuidSource);
  }

  [Fact]
  public void ApplyDto_KeepsTheStoredPairWhenTheIncomingIdentifierIsNull()
  {
    // A failed read beats with a source beside a null value, and relabeling the stored identifier
    // would show wrong provenance on the overview.
    var device = StoredDevice();

    DevicePropertyWriter.ApplyDto(
      device,
      UpdateDto() with { MachineUuid = null!, MachineUuidSource = "incoming-source" });

    Assert.Equal("stored-uuid", device.MachineUuid);
    Assert.Equal("stored-source", device.MachineUuidSource);
  }

  [Fact]
  public void ApplyDto_LeavesColumnsTheServerOwnsAlone()
  {
    var stored = StoredDevice();
    var device = StoredDevice();

    DevicePropertyWriter.ApplyDto(device, UpdateDto());

    AssertServerOwnedColumnsUnchanged(stored, device);
  }

  [Fact]
  public void ApplyDto_TruncatesAnOverLongStringToTheColumnLimit()
  {
    var device = StoredDevice();
    var incoming = new string('x', Device.MaxNameLength + 25);

    DevicePropertyWriter.ApplyDto(device, UpdateDto() with { Name = incoming });

    Assert.Equal(incoming[..Device.MaxNameLength], device.Name);
  }

  [Fact]
  public void ApplyDto_WritesEveryColumnTheAgentOwns()
  {
    var dto = UpdateDto();
    var device = StoredDevice();

    DevicePropertyWriter.ApplyDto(device, dto);

    AssertEveryDtoColumnWasWritten(dto, device);
  }

  private static void AssertDrivesSurvive(DeviceUpdateRequestDto dto)
  {
    var device = StoredDevice();

    DevicePropertyWriter.ApplyDto(device, dto);

    Assert.Equal("stored-drive", Assert.Single(device.Drives).Name);

    // The rest of the update still lands, which is the reason the drive list is sanitized rather than
    // the beat refused.
    Assert.Equal(dto.Name, device.Name);
    Assert.Equal(dto.CpuUtilization, device.CpuUtilization);
  }

  /// <summary>
  ///   Walks the payload rather than a list of expectations, so a field added to the DTO and left
  ///   unassigned fails here instead of silently never reaching the row.
  /// </summary>
  private static void AssertEveryDtoColumnWasWritten(DeviceUpdateRequestDto dto, Device device)
  {
    foreach (var incoming in typeof(DeviceUpdateRequestDto).GetProperties())
    {
      if (_ownedElsewhere.Contains(incoming.Name))
      {
        continue;
      }

      var column = typeof(Device).GetProperty(incoming.Name);

      // An incoming field with no column of the same name has nowhere to land.
      if (column is null)
      {
        continue;
      }

      Assert.Equal(incoming.GetValue(dto), column.GetValue(device));
    }
  }

  private static void AssertServerOwnedColumnsUnchanged(Device stored, Device device)
  {
    // Without this, a writer that did nothing at all would satisfy every assertion below.
    Assert.NotEqual(stored.Name, device.Name);

    Assert.Equal(stored.Id, device.Id);
    Assert.Equal(stored.TenantId, device.TenantId);
    Assert.Equal(stored.Alias, device.Alias);
    Assert.Equal(stored.ConnectionId, device.ConnectionId);
    Assert.Equal(stored.CustomerId, device.CustomerId);
    Assert.Equal(stored.DeviceGroupId, device.DeviceGroupId);
    Assert.Equal(stored.IsOnline, device.IsOnline);
    Assert.Equal(stored.LastSeen, device.LastSeen);
    Assert.Equal(stored.PublicIpV4, device.PublicIpV4);
    Assert.Equal(stored.PublicIpV6, device.PublicIpV6);
    Assert.Equal(stored.PublicKey, device.PublicKey);
  }

  private static Device StoredDevice() => new()
  {
    Id = _storedDeviceId,
    TenantId = _storedTenantId,
    AgentVersion = "0.0.1",
    Alias = "operator-alias",
    ConnectionId = "stored-connection",
    CpuUtilization = 3,
    CurrentUsers = ["stored-user"],
    CustomerId = new Guid("33333333-3333-3333-3333-333333333333"),
    DeviceGroupId = new Guid("44444444-4444-4444-4444-444444444444"),
    DnsHostName = "stored-host",
    Drives = [new Drive { Name = "stored-drive", TotalSize = 10, FreeSpace = 5 }],
    Is64Bit = false,
    IsOnline = true,
    LastSeen = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero),
    LocalIpV4 = "10.0.0.1",
    LocalIpV6 = "fe80::1",
    MacAddresses = ["00:00:00:00:00:01"],
    MachineUuid = "stored-uuid",
    MachineUuidSource = "stored-source",
    Name = "stored-name",
    OsArchitecture = Architecture.X86,
    OsDescription = "stored-os",
    Platform = SystemPlatform.Windows,
    ProcessorCount = 1,
    PublicIpV4 = "203.0.113.7",
    PublicIpV6 = "2001:db8::7",
    PublicKey = "stored-public-key",
    TotalMemory = 10,
    TotalStorage = 10,
    UsedMemory = 5,
    UsedStorage = 5
  };

  private static DeviceUpdateRequestDto UpdateDto() => new(
    Id: _incomingDeviceId,
    TenantId: _incomingTenantId,
    Name: "incoming-name",
    AgentVersion: "9.9.9",
    Is64Bit: true,
    OsArchitecture: Architecture.Arm64,
    OsDescription: "incoming-os",
    Platform: SystemPlatform.Linux,
    ProcessorCount: 12,
    CpuUtilization: 41.5,
    TotalMemory: 2048,
    TotalStorage: 4096,
    UsedMemory: 1024,
    UsedStorage: 2048,
    CurrentUsers: ["incoming-user"],
    MacAddresses: ["AA:BB:CC:DD:EE:FF"],
    LocalIpV4: "10.1.2.3",
    LocalIpV6: "fe80::99",
    Drives: [new Drive { Name = "incoming-drive", TotalSize = 4096, FreeSpace = 2048 }],
    DnsHostName: "incoming-host",
    MachineUuid: "incoming-uuid",
    MachineUuidSource: "incoming-source");
}
