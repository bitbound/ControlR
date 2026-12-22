using System.Runtime.InteropServices;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;

namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
///  Represents the information an agent reports about the machine it runs on.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record DeviceUpdateRequestDto(
    Guid Id,
    Guid TenantId, // Required for bootstrapping
    string Name,
    string AgentVersion,
    bool Is64Bit,
    Architecture OsArchitecture,
    string OsDescription,
    SystemPlatform Platform,
    int ProcessorCount,
    double CpuUtilization,
    double TotalMemory,
    double TotalStorage,
    double UsedMemory,
    double UsedStorage,
    string[] CurrentUsers,
    string[] MacAddresses,
    string LocalIpV4,
    string LocalIpV6,
    IReadOnlyList<Drive> Drives,
    string DnsHostName = "",
    // A beat that asks for a broadcast even when nothing changed. The handshake ignores it.
    bool Force = false,
    // Agents older than this field send nothing for either, and the server keeps the stored value.
    string? MachineUuid = null,
    string? MachineUuidSource = null
);
