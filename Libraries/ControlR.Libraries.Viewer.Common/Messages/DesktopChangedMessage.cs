namespace ControlR.Libraries.Viewer.Common.Messages;
internal class DesktopChangedMessage(Guid sessionId)
{
  public Guid SessionId { get; } = sessionId;
}
