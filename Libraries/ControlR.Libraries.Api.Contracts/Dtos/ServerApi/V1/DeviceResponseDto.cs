using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text.Json.Serialization;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1;

[MessagePackObject(keyAsPropertyName: true)]
public record DeviceResponseDto(
  string Name,
  string AgentVersion,
  double CpuUtilization,
  Guid Id,
  bool Is64Bit,
  bool IsOnline,
  DateTimeOffset LastSeen,
  Architecture OsArchitecture,
  SystemPlatform Platform,
   int ProcessorCount,
   string ConnectionId,
   string OsDescription,
   Guid TenantId,
   double TotalMemory,
   double TotalStorage,
   double UsedMemory,
   double UsedStorage,
   IReadOnlyList<string> CurrentUsers,
   IReadOnlyList<string> MacAddresses,
   string PublicIpV4,
   string PublicIpV6,
   string LocalIpV4,
   string LocalIpV6,
   IReadOnlyList<Drive> Drives,
  bool IsOutdated,
  string DnsHostName = "",
  string? MachineUuid = null,
  string? MachineUuidSource = null)
{
  public ImmutableArray<Guid>? TagIds { get; set; }

  public Guid? AgentInstallerKeyId { get; init; }

  public string? Alias { get; init; }

  public Guid? CustomerId { get; init; }

  public string? CustomerName { get; init; }

  [IgnoreDataMember]
  [JsonIgnore]
  public double UsedMemoryPercent => UsedMemory / TotalMemory;

  [IgnoreDataMember]
  [JsonIgnore]
  public double UsedStoragePercent => UsedStorage / TotalStorage;
}
