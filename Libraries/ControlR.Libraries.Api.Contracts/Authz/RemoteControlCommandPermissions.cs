using ControlR.Libraries.Api.Contracts.Dtos.RemoteControlDtos;

namespace ControlR.Libraries.Api.Contracts.Authz;

/// yet. The UI checks the same permissions per control, and the planned enforcement will read
/// this map so the two cannot drift from the grant model.
public static class RemoteControlCommandPermissions
{
  public static string GetRequiredPermission(RemoteControlDtoType dtoType) => dtoType switch
  {
    RemoteControlDtoType.ClipboardText => PermissionNames.DeviceClipboardWrite,
    RemoteControlDtoType.RequestClipboardText => PermissionNames.DeviceClipboardRead,
    RemoteControlDtoType.ToggleBlockInput => PermissionNames.DeviceRemoteControlBlockInput,
    RemoteControlDtoType.TogglePrivacyScreen => PermissionNames.DeviceRemoteControlPrivacyScreen,
    RemoteControlDtoType.RequestKeyFrame
      or RemoteControlDtoType.UpdateCaptureSettings
      or RemoteControlDtoType.CloseRemoteControlSession => PermissionNames.DeviceRemoteControlConnect,
    _ => PermissionNames.DeviceRemoteControlInteract
  };
}
