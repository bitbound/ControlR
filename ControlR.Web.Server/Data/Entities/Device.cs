using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Runtime.InteropServices;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Web.Server.Data.Entities.Bases;

namespace ControlR.Web.Server.Data.Entities;

public class Device : TenantEntityBase
{
  public const int MaxAgentVersionLength = 50;
  public const int MaxDnsHostNameLength = 255;
  public const int MaxLocalIpV4Length = 15;
  public const int MaxLocalIpV6Length = 39;
  public const int MaxMachineUuidLength = 64;
  public const int MaxMachineUuidSourceLength = 32;
  public const int MaxNameLength = 100;
  public const int MaxOsDescriptionLength = 300;

  public Guid? AgentInstallerKeyId { get; set; }

  [StringLength(MaxAgentVersionLength)]
  public string AgentVersion { get; set; } = string.Empty;

  [StringLength(100)]
  public string Alias { get; set; } = string.Empty;
  public string ConnectionId { get; set; } = string.Empty;
  public double CpuUtilization { get; set; }
  public string[] CurrentUsers { get; set; } = [];
  public Customer? Customer { get; set; }
  public Guid? CustomerId { get; set; }
  public Guid? DeviceGroupId { get; set; }
  public List<DeviceGroupMember>? DeviceGroupMembers { get; set; }

  [StringLength(MaxDnsHostNameLength)]
  public string DnsHostName { get; set; } = string.Empty;
  public List<Drive> Drives { get; set; } = [];
  public bool Is64Bit { get; set; }
  public bool IsOnline { get; set; }
  public DateTimeOffset LastSeen { get; set; }

  [StringLength(MaxLocalIpV4Length)]
  public string LocalIpV4 { get; set; } = string.Empty;

  [StringLength(MaxLocalIpV6Length)]
  public string LocalIpV6 { get; set; } = string.Empty;
  public List<LogonToken>? LogonTokens { get; set; }
  public string[] MacAddresses { get; set; } = [];

  [StringLength(MaxMachineUuidLength)]
  public string? MachineUuid { get; set; }

  [StringLength(MaxMachineUuidSourceLength)]
  public string? MachineUuidSource { get; set; }

  [StringLength(MaxNameLength)]
  public string Name { get; set; } = string.Empty;
  public Architecture OsArchitecture { get; set; }

  [StringLength(MaxOsDescriptionLength)]
  public string OsDescription { get; set; } = string.Empty;
  public SystemPlatform Platform { get; set; }
  public int ProcessorCount { get; set; }

  [StringLength(15)]
  public string PublicIpV4 { get; set; } = string.Empty;

  [StringLength(39)]
  public string PublicIpV6 { get; set; } = string.Empty;

  [StringLength(100)]
  public string PublicKey { get; set; } = string.Empty;
  public List<Tag>? Tags { get; set; }
  public double TotalMemory { get; set; }
  public double TotalStorage { get; set; }
  public double UsedMemory { get; set; }

  [NotMapped]
  public double UsedMemoryPercent => UsedMemory / TotalMemory;
  public double UsedStorage { get; set; }

  [NotMapped]
  public double UsedStoragePercent => UsedStorage / TotalStorage;
}