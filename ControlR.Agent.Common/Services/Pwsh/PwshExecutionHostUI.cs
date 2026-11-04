using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Host;
using System.Security;
using System.Text;
using ControlR.Agent.Common.Services.Terminal;

namespace ControlR.Agent.Common.Services.Pwsh;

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
