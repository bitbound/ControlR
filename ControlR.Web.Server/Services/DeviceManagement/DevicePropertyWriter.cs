using System.Diagnostics.CodeAnalysis;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Web.Server.Services.DeviceManagement;

/// <summary>
///   Copies the agent's values onto a <see cref="Device"/> entity. Columns are admitted by name here,
///   so a new field on <see cref="DeviceUpdateRequestDto"/> is not persisted until someone adds it.
/// </summary>
internal static class DevicePropertyWriter
{
  /// <summary>
  ///   Applies an update DTO. The row key, tenant, and <c>LastSeen</c> are server-owned and not written here.
  /// </summary>
  internal static void ApplyDto(Device device, DeviceUpdateRequestDto dto)
  {
    device.AgentVersion = Bounded(dto.AgentVersion, device.AgentVersion, Device.MaxAgentVersionLength);
    device.CpuUtilization = dto.CpuUtilization;
    device.CurrentUsers = IfChanged(dto.CurrentUsers, device.CurrentUsers);
    device.DnsHostName = Bounded(dto.DnsHostName, device.DnsHostName, Device.MaxDnsHostNameLength);
    device.Is64Bit = dto.Is64Bit;
    device.LocalIpV4 = Bounded(dto.LocalIpV4, device.LocalIpV4, Device.MaxLocalIpV4Length);
    device.LocalIpV6 = Bounded(dto.LocalIpV6, device.LocalIpV6, Device.MaxLocalIpV6Length);
    device.MacAddresses = IfChanged(dto.MacAddresses, device.MacAddresses);

    // A failed read reports a source beside a null value, so only a present value may move the pair.
    if (dto.MachineUuid is not null)
    {
      device.MachineUuid = Bounded(dto.MachineUuid, device.MachineUuid, Device.MaxMachineUuidLength);
      device.MachineUuidSource = Bounded(dto.MachineUuidSource, device.MachineUuidSource, Device.MaxMachineUuidSourceLength);
    }

    device.Name = Bounded(dto.Name, device.Name, Device.MaxNameLength);
    device.OsArchitecture = dto.OsArchitecture;
    device.OsDescription = Bounded(dto.OsDescription, device.OsDescription, Device.MaxOsDescriptionLength);
    device.Platform = dto.Platform;
    device.ProcessorCount = dto.ProcessorCount;
    device.TotalMemory = dto.TotalMemory;
    device.TotalStorage = dto.TotalStorage;
    device.UsedMemory = dto.UsedMemory;
    device.UsedStorage = dto.UsedStorage;

    ApplyDrives(device, dto.Drives);
  }

  /// <summary>
  ///   Replaces the drives only when the list changed. A null or empty list means the enumeration
  ///   failed, so the stored list stands.
  /// </summary>
  private static void ApplyDrives(Device device, IReadOnlyList<Drive>? drives)
  {
    // EF compares a reassigned collection by reference, so equal content still marks the column modified.
    var incoming = drives?.Where(static x => x is not null).ToArray();

    if (incoming is null || incoming.Length == 0 || device.Drives.SequenceEqual(incoming))
    {
      return;
    }

    device.Drives = [.. incoming];
  }

  /// <summary>
  ///   Keeps the stored value when the field is omitted, and truncates past the column limit. Nothing
  ///   upstream bounds an agent-supplied string.
  /// </summary>
  [return: NotNullIfNotNull(nameof(current))]
  private static string? Bounded(string? incoming, string? current, int maxLength)
  {
    if (incoming is null)
    {
      return current;
    }

    return incoming.Length > maxLength ? incoming[..maxLength] : incoming;
  }

  private static string[] IfChanged(string[]? incoming, string[] current)
  {
    if (incoming is null || current.SequenceEqual(incoming))
    {
      return current;
    }

    return incoming;
  }
}
