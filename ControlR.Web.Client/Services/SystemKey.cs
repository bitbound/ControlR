namespace ControlR.Web.Client.Services;

/// <summary>
/// A button in the system key strip. A modifier button holds its strokes until a key is pressed,
/// and a button with a single stroke is tapped outright.
/// </summary>
public sealed record SystemKey(string Label, IReadOnlyList<KeyStroke> Strokes);
