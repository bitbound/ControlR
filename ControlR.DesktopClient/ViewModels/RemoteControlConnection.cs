namespace ControlR.DesktopClient.ViewModels;

internal record RemoteControlConnection(
  Guid SessionId, 
  string? ViewerName,
  DateTimeOffset ConnectedAt);