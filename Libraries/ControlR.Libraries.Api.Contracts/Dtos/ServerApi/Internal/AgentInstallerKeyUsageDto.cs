namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.Internal;

public record AgentInstallerKeyUsageDto(
    Guid Id,
    Guid DeviceId,
    string? DeviceName,
    string? DeviceAlias,
    DateTimeOffset Timestamp,
    string? RemoteIpAddress);
