namespace ControlR.DesktopClient.Mac.RenderReadiness;

/// <summary>
///   Outcome of a wait. <c>Ready</c> is false only when the wait limit was reached with the probe
///   still failing. <c>Attempts</c> counts probe consultations, including the successful one.
/// </summary>
public sealed record RenderTimerReadinessOutcome(bool Ready, int Attempts, TimeSpan Elapsed);
