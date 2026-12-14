using System.Runtime.InteropServices;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Web.Server.Tests.Helpers;

/// <summary>
/// Builds the device payload an agent reports when it enrolls, for tests that drive enrollment
/// through the coordinator.
/// </summary>
internal static class TestDeviceDtos
{
  public static DeviceUpdateRequestDto Create(Guid tenantId, Guid? deviceId = null)
  {
    var id = deviceId ?? Guid.NewGuid();
    return new DeviceUpdateRequestDto(
      Name: $"Test Device {id}",
      AgentVersion: "1.0.0",
      CpuUtilization: 25.0,
      Id: id,
      Is64Bit: true,
      OsArchitecture: Architecture.X64,
      Platform: SystemPlatform.Windows,
      ProcessorCount: 8,
      OsDescription: "Windows 11 Pro",
      TenantId: tenantId,
      TotalMemory: 16384,
      TotalStorage: 512000,
      UsedMemory: 8192,
      UsedStorage: 256000,
      CurrentUsers: ["TestUser"],
      MacAddresses: ["00:11:22:33:44:55"],
      LocalIpV4: "10.0.0.1",
      LocalIpV6: "fe80::1",
      Drives: [new Drive { Name = "C:", VolumeLabel = "System", TotalSize = 512000, FreeSpace = 256000 }]);
  }
}
