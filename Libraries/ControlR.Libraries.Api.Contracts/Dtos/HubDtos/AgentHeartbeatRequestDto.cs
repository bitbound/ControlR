using System.Runtime.InteropServices;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;

namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
///   Unsigned per-beat device telemetry. Identity evidence and the tenant are established once by
///   <c>AuthenticateAgent</c>, so a beat carries neither a signature nor a <c>TenantId</c>. The
///   server cross-checks <see cref="Id"/> against the identity stored on the connection.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record AgentHeartbeatRequestDto(
    Guid Id,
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
    string DnsHostName
);
