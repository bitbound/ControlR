namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1;

[MessagePackObject(keyAsPropertyName: true)]
public record DeviceSummaryDto(
    Guid Id,
    string Name,
    DateTimeOffset LastSeen,
    string AgentVersion,
    string PublicIpV4,
    string PublicIpV6,
    string? MachineUuid,
    string? MachineUuidSource,
    Guid? AgentInstallerKeyId = null);
