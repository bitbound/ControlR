namespace ControlR.Agent.Shared.Models;

/// <summary>
/// The outcome of one install attempt, carrying the process exit code the installer reports when
/// this attempt fails. Success carries the <see cref="AgentInstallOutcome"/>; failure carries the
/// exit code from <see cref="InstallerExitCodes"/> and the reason the install stopped.
/// </summary>
public sealed record AgentInstallResult
{
  public AgentInstallOutcome? Outcome { get; init; }
  public int ExitCode { get; init; }
  public string? Reason { get; init; }
  public Exception? Exception { get; init; }

  public bool IsSuccess => Outcome is not null;

  public static AgentInstallResult Ok(AgentInstallOutcome outcome) =>
    new() { Outcome = outcome, ExitCode = InstallerExitCodes.Success };

  public static AgentInstallResult HandedOff(int exitCode) =>
    new() { Outcome = AgentInstallOutcome.HandedOff, ExitCode = exitCode };

  public static AgentInstallResult Fail(int exitCode, string reason) =>
    new() { ExitCode = exitCode, Reason = reason };

  public static AgentInstallResult Fail(int exitCode, Exception exception) =>
    new() { ExitCode = exitCode, Reason = exception.Message, Exception = exception };

  public static AgentInstallResult Fail(int exitCode, Exception exception, string reason) =>
    new() { ExitCode = exitCode, Reason = reason, Exception = exception };
}
