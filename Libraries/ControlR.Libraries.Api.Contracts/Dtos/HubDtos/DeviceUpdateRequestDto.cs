using System.Runtime.InteropServices;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;

namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
///   Everything an agent reports about the machine it runs on. The handshake sends it signed and a beat
///   sends it unsigned, so only the handshake's TenantId is trusted.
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
    string DnsHostName = ""
);
