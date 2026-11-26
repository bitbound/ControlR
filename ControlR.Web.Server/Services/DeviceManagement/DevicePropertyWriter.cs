using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Web.Server.Services.DeviceManagement;

/// <summary>
///   Copies agent-reported values onto a <see cref="Device"/> entity. Each column is assigned by name,
///   so a field added to <see cref="DeviceUpdateRequestDto"/> reaches nothing until a line here admits it.
/// </summary>
internal static class DevicePropertyWriter
{
  /// <summary>
  ///   Applies a report. Neither caller may write the row key, the tenant or <c>LastSeen</c>, so none of
  ///   them appear here.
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
  ///   Replaces the drives only when usable entries differ. An empty result means the enumeration
  ///   failed, since a machine always reports a volume. The stored list stands for that and for a null.
  /// </summary>
  private static void ApplyDrives(Device device, IReadOnlyList<Drive>? drives)
  {
    // EF compares a reassigned collection by reference, so equal content still marks the column modified.
    var reported = drives?.Where(static x => x is not null).ToArray();

    if (reported is null || reported.Length == 0 || device.Drives.SequenceEqual(reported))
    {
      return;
    }

    device.Drives = [.. reported];
  }

  /// <summary>
  ///   Keeps the stored value when the report omits the field, and truncates text past the column limit,
  ///   because nothing upstream of here bounds an agent-reported string.
  /// </summary>
  private static string Bounded(string? reported, string current, int maxLength)
  {
    if (reported is null)
    {
      return current;
    }

    return reported.Length > maxLength ? reported[..maxLength] : reported;
  }

  private static string[] IfChanged(string[]? reported, string[] current)
  {
    if (reported is null || current.SequenceEqual(reported))
    {
      return current;
    }

    return reported;
  }
}
