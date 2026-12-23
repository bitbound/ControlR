namespace ControlR.Agent.Shared.Models;

/// <summary>
/// The result of one install attempt, carrying the exit code the installer process returns when the
/// attempt fails.
/// </summary>
public sealed record AgentInstallResult
{
  private AgentInstallResult() { }

  public AgentInstallOutcome? Outcome { get; init; }
  public int ExitCode { get; init; }
  public string Reason { get; init; } = string.Empty;

  public bool IsSuccess => Outcome is not null;

  public static AgentInstallResult Ok(AgentInstallOutcome outcome) =>
    new() { Outcome = outcome, ExitCode = InstallerExitCodes.Success };

  public static AgentInstallResult Fail(int exitCode, string reason) =>
    new() { ExitCode = exitCode, Reason = reason };

  public static AgentInstallResult Fail(int exitCode, Exception exception) =>
    new() { ExitCode = exitCode, Reason = exception.Message };
}
