using System.Collections.ObjectModel;
using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Host;
using System.Security;
using System.Text;
using ControlR.Agent.Common.Services.Terminal;

namespace ControlR.Agent.Common.Services.Pwsh;

/// <summary>
/// Non-interactive host that collects whatever a command writes through the host interface, so
/// <c>Write-Host</c> and formatted output land in the same buffers as the success and error streams.
/// </summary>
internal class PwshExecutionHost : PSHost
{
  private readonly Guid _instanceId = Guid.NewGuid();
  private readonly PwshExecutionHostUI _ui;

  public PwshExecutionHost(StringBuilder standardOutput, StringBuilder standardError)
  {
    _ui = new PwshExecutionHostUI(standardOutput, standardError);
  }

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
    // A one-shot command never nests a prompt.
  }

  public override void ExitNestedPrompt()
  {
    // A one-shot command never nests a prompt.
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

internal class PwshExecutionHostUI(StringBuilder standardOutput, StringBuilder standardError) : PSHostUserInterface
{
  private readonly TerminalRawUI _rawUI = new();
  private readonly StringBuilder _standardError = standardError;
  private readonly StringBuilder _standardOutput = standardOutput;

  public override PSHostRawUserInterface RawUI => _rawUI;

  public override Dictionary<string, PSObject> Prompt(string caption, string message, Collection<FieldDescription> descriptions) => [];

  public override int PromptForChoice(string caption, string message, Collection<ChoiceDescription> choices, int defaultChoice) => defaultChoice;

  public override PSCredential PromptForCredential(string caption, string message, string userName, string targetName) =>
    new(userName, new SecureString());

  public override PSCredential PromptForCredential(string caption, string message, string userName, string targetName, PSCredentialTypes allowedCredentialTypes, PSCredentialUIOptions options) =>
    new(userName, new SecureString());

  public override string ReadLine() => string.Empty;

  public override SecureString ReadLineAsSecureString() => new();

  public override void Write(string value) => _standardOutput.Append(value);

  public override void Write(ConsoleColor foregroundColor, ConsoleColor backgroundColor, string value) => _standardOutput.Append(value);

  public override void WriteDebugLine(string message) => _standardOutput.AppendLine($"DEBUG: {message}");

  public override void WriteErrorLine(string value) => _standardError.AppendLine(value);

  public override void WriteLine(string value) => _standardOutput.AppendLine(value);

  public override void WriteProgress(long sourceId, ProgressRecord record)
  {
    // Progress is noise for a command with no viewer watching it.
  }

  public override void WriteVerboseLine(string message) => _standardOutput.AppendLine($"VERBOSE: {message}");

  public override void WriteWarningLine(string message) => _standardOutput.AppendLine($"WARNING: {message}");
}
