using System.Collections.Concurrent;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Text;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;

namespace ControlR.Agent.Common.Services.Pwsh;

/// <summary>
/// Runs one PowerShell command to completion in an embedded runspace and returns its exit code,
/// captured output streams, and whether it hit the caller's timeout. Kept separate from the
/// hub-backed <c>TerminalSession</c>, which streams to a viewer and has no per-command exit code.
/// </summary>
public interface IPwshExecutionService
{
  bool Cancel(Guid executionId);

  Task<Result<PwshExecuteResponseDto>> Execute(
    string command,
    int timeoutSeconds,
    Guid executionId,
    CancellationToken cancellationToken);
}

internal class PwshExecutionService(
  ISystemEnvironment systemEnvironment,
  ILogger<PwshExecutionService> logger) : IPwshExecutionService
{
  private const string ElisionMarker = "\n... output truncated ...\n";
  private const int OutputWidth = 4096;
  private const int TimedOutExitCode = -1;

  private readonly ILogger<PwshExecutionService> _logger = logger;
  private readonly ConcurrentDictionary<Guid, PowerShell> _running = new();
  private readonly ISystemEnvironment _systemEnvironment = systemEnvironment;

  public bool Cancel(Guid executionId)
  {
    if (!_running.TryRemove(executionId, out var powerShell))
    {
      return false;
    }

    try
    {
      // Stopping waits on the pipeline thread, so it goes out on a callback rather than holding the
      // hub handler that delivered the cancel.
      powerShell.BeginStop(asyncResult => powerShell.EndStop(asyncResult), null);
      return true;
    }
    catch (ObjectDisposedException)
    {
      return false;
    }
  }

  public async Task<Result<PwshExecuteResponseDto>> Execute(
    string command,
    int timeoutSeconds,
    Guid executionId,
    CancellationToken cancellationToken)
  {
    var standardOutput = new StringBuilder();
    var standardError = new StringBuilder();
    var host = new PwshExecutionHost(standardOutput, standardError);

    using var runspace = RunspaceFactory.CreateRunspace(host);
    runspace.Open();
    runspace.SessionStateProxy.Path.SetLocation(_systemEnvironment.StartupDirectory);

    using var powerShell = PowerShell.Create();
    powerShell.Runspace = runspace;
    _running[executionId] = powerShell;

    await ApplyExecutionPolicy(runspace);

    powerShell.AddScript(command);

    PSDataCollection<PSObject> successStream = [];
    var timedOut = false;
    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

    try
    {
      // The overload that takes an output collection never fills it; the returned collection is the
      // success stream.
      successStream = await powerShell.InvokeAsync().WaitAsync(timeoutCts.Token);
    }
    catch (OperationCanceledException)
    {
      timedOut = true;
      powerShell.Stop();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while executing PowerShell command.");
      standardError.AppendLine(ex.Message);
    }
    finally
    {
      _running.TryRemove(executionId, out _);

      // Render enumerates the collection, and its enumerator waits for the collection to close.
      successStream.Complete();
    }

    standardOutput.Append(Render(runspace, successStream));
    AppendErrorStream(powerShell, standardError);

    var (stdout, stdoutTruncated) = Truncate(standardOutput.ToString());
    var (stderr, stderrTruncated) = Truncate(standardError.ToString());

    return Result.Ok(
      new PwshExecuteResponseDto(
        timedOut ? TimedOutExitCode : ReadExitCode(host, runspace, powerShell),
        stdout,
        stdoutTruncated,
        stderr,
        stderrTruncated,
        timedOut));
  }

  private static void AppendErrorStream(PowerShell powerShell, StringBuilder standardError)
  {
    foreach (var errorRecord in powerShell.Streams.Error)
    {
      standardError.AppendLine(errorRecord.ToString());
    }
  }

  private static int ReadExitCode(
    PwshExecutionHost host,
    Runspace runspace,
    PowerShell powerShell)
  {
    if (host.RequestedExitCode is int requestedExitCode)
    {
      return requestedExitCode;
    }

    if (runspace.SessionStateProxy.PSVariable.GetValue("LASTEXITCODE") is int lastExitCode)
    {
      return lastExitCode;
    }

    return powerShell.HadErrors ? 1 : 0;
  }

  /// <summary>
  /// Formats the success stream the way a console would, so objects arrive as tables rather than
  /// bare type names.
  /// </summary>
  private static string Render(Runspace runspace, PSDataCollection<PSObject> pipelineOutput)
  {
    if (pipelineOutput.Count == 0)
    {
      return string.Empty;
    }

    using var formatter = PowerShell.Create();
    formatter.Runspace = runspace;
    formatter.AddCommand("Out-String");
    formatter.AddParameter("Width", OutputWidth);

    var rendered = formatter.Invoke(pipelineOutput.AsEnumerable());
    return string.Concat(rendered.Select(x => x?.BaseObject?.ToString()));
  }

  private static string TakeUtf8Prefix(string value, int maxBytes)
  {
    var bytes = Encoding.UTF8.GetBytes(value);
    return bytes.Length <= maxBytes ?
      value :
      Encoding.UTF8.GetString(bytes, 0, maxBytes);
  }

  private static string TakeUtf8Suffix(string value, int maxBytes)
  {
    var bytes = Encoding.UTF8.GetBytes(value);
    return bytes.Length <= maxBytes ?
      value :
      Encoding.UTF8.GetString(bytes, bytes.Length - maxBytes, maxBytes);
  }

  /// <summary>
  /// Keeps the beginning and the end of an over-long stream, since a table's header and the summary at
  /// the foot of a log are both things a caller reads.
  /// </summary>
  private static (string Value, bool Truncated) Truncate(string value)
  {
    if (Encoding.UTF8.GetByteCount(value) <= AppConstants.PwshMaxOutputBytesPerStream)
    {
      return (value, false);
    }

    var contentBudget = AppConstants.PwshMaxOutputBytesPerStream
                        - Encoding.UTF8.GetByteCount(ElisionMarker);
    var half = contentBudget / 2;
    var head = TakeUtf8Prefix(value, half);
    var tail = TakeUtf8Suffix(value, contentBudget - Encoding.UTF8.GetByteCount(head));

    return ($"{head}{ElisionMarker}{tail}", true);
  }

  /// <summary>
  /// Applies the same policy the interactive terminal does, so a script that runs there also runs here.
  /// </summary>
  private async Task ApplyExecutionPolicy(Runspace runspace)
  {
    if (!_systemEnvironment.IsWindows())
    {
      return;
    }

    using var powerShell = PowerShell.Create();
    powerShell.Runspace = runspace;
    powerShell.AddScript("Set-ExecutionPolicy -ExecutionPolicy RemoteSigned -Scope Process");
    await powerShell.InvokeAsync();
  }
}
