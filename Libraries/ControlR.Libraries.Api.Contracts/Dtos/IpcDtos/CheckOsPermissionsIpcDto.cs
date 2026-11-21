namespace ControlR.Libraries.Api.Contracts.Dtos.IpcDtos;

/// <summary>
/// IPC request to check OS-level desktop client permission status.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record CheckOsPermissionsIpcDto(
  int TargetProcessId,
  DesktopClientPermissionScope Scope = DesktopClientPermissionScope.RemoteControl);
