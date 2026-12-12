namespace ControlR.DesktopClient.Common.ServiceInterfaces;

public sealed record DesktopClientPermissionState(
  bool ArePermissionsGranted,
  string? Reason = null,
  bool? IsAccessibilityGranted = null,
  bool? IsScreenCaptureGranted = null,
  bool? IsWaylandRemoteControlGranted = null);
