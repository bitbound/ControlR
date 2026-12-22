namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1;

[MessagePackObject(keyAsPropertyName: true)]
public record DeviceSummaryDto(
    Guid Id,
    DateTimeOffset LastSeen,
    string AgentVersion,
    Guid? AgentInstallerKeyId = null,
    string? MachineUuid = null,
    string? MachineUuidSource = null);
