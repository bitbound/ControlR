namespace ControlR.Assist.Services.Session;

/// <summary>
/// Customer-controlled session permissions, read by the command gate on every inbound viewer command.
/// </summary>
public sealed class AssistInputGate
{
  public volatile bool IsViewOnly;
}
