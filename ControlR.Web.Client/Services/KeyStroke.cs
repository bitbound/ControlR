namespace ControlR.Web.Client.Services;

/// <summary>
/// One key event on the wire, in the key and code pair the remote input simulators expect.
/// </summary>
public sealed record KeyStroke(string Key, string Code)
{
  public static readonly KeyStroke Alt = new("Alt", "AltLeft");
  public static readonly KeyStroke AltGraph = new("AltGraph", "AltRight");
  public static readonly KeyStroke AltRight = new("Alt", "AltRight");
  public static readonly KeyStroke Control = new("Control", "ControlLeft");
  public static readonly KeyStroke Delete = new("Delete", "Delete");
  public static readonly KeyStroke Escape = new("Escape", "Escape");
  public static readonly KeyStroke Meta = new("Meta", "MetaLeft");
  public static readonly KeyStroke Shift = new("Shift", "ShiftLeft");
  public static readonly KeyStroke Tab = new("Tab", "Tab");
}
