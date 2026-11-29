using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Host;
using System.Text;
using ControlR.Libraries.Branding;

namespace ControlR.Agent.Common.Services.Pwsh;

/// <summary>
/// Non-interactive host that collects whatever a command writes through the host interface, so
/// <c>Write-Host</c> lands in the same buffer as the success stream.
/// </summary>
internal class PwshExecutionHost(StringBuilder standardOutput, StringBuilder standardError) : PSHost
{
  private readonly Guid _instanceId = Guid.NewGuid();
  private readonly PwshExecutionHostUI _ui = new(standardOutput, standardError);

  public override CultureInfo CurrentCulture => CultureInfo.CurrentCulture;

  public override CultureInfo CurrentUICulture => CultureInfo.CurrentUICulture;

  public override Guid InstanceId => _instanceId;

  public override string Name => $"{BrandingConstants.BrandName} Pwsh Execution Host";

  /// <summary>
  /// Set when the command itself calls <c>exit</c>. Null when it did not.
  /// </summary>
  public int? RequestedExitCode { get; private set; }

  public override PSHostUserInterface UI => _ui;

  // Get-Host returns this, so a script that checks it for a PowerShell version must see the engine's
  // version rather than the host's own.
  public override Version Version => PSVersionInfo.PSVersion;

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
