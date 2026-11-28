namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

/// <summary>
/// The devices a target list reaches, counting only those the caller may run scripts on.
/// </summary>
public record ScriptTargetPreviewResponseDto(
  IReadOnlyList<ScriptTargetPreviewDeviceDto> Devices,
  int TotalDevices);

public record ScriptTargetPreviewDeviceDto(
  Guid Id,
  string Name,
  string Alias,
  bool IsOnline,
  string? CustomerName);
