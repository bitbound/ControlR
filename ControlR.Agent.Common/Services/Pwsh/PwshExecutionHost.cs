using System.Globalization;
using System.Management.Automation.Host;
using System.Text;

namespace ControlR.Agent.Common.Services.Pwsh;

/// <summary>
/// Non-interactive host that collects whatever a command writes through the host interface, so
/// <c>Write-Host</c> and formatted output land in the same buffers as the success and error streams.
/// A one-shot command never nests a prompt and never gets an answer to a prompt it issues.
/// </summary>
internal class PwshExecutionHost(StringBuilder standardOutput, StringBuilder standardError) : PSHost
{
  private readonly Guid _instanceId = Guid.NewGuid();
  private readonly PwshExecutionHostUI _ui = new(standardOutput, standardError);

  public override CultureInfo CurrentCulture => CultureInfo.CurrentCulture;

  public override CultureInfo CurrentUICulture => CultureInfo.CurrentUICulture;

  public override Guid InstanceId => _instanceId;

  public override string Name => "ControlR Pwsh Execution Host";

  /// <summary>
  /// Set when the command itself calls <c>exit</c>. Null when it did not.
  /// </summary>
  public int? RequestedExitCode { get; private set; }

  public override PSHostUserInterface UI => _ui;

  public override Version Version => new(1, 0, 0, 0);

  public override void EnterNestedPrompt()
  {
  }

  public override void ExitNestedPrompt()
  {
  }

  public override void NotifyBeginApplication()
  {
  }

  public override void NotifyEndApplication()
  {
  }

  public override void SetShouldExit(int exitCode)
  {
    RequestedExitCode = exitCode;
  }
}
