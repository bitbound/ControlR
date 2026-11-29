using System.Collections.Concurrent;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Text;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;

namespace ControlR.Agent.Common.Services.Pwsh;

/// <summary>
/// Runs one PowerShell command to completion in an embedded runspace and returns its exit code and
/// captured output.
/// </summary>
public interface IPwshCommandRunner
{
  bool Cancel(Guid executionId);

  /// <summary>
  /// Runs one command and returns its captured output. <paramref name="maxBytesPerStream"/> bounds each
  /// stream because the interactive path answers over the hub, where the response has to fit a message.
  /// A value of zero or less keeps the whole stream, which is what a background script upload does.
  /// </summary>
  Task<Result<PwshExecuteResponseDto>> Execute(
    string command,
    TimeSpan timeout,
    Guid executionId,
    CancellationToken cancellationToken,
    int maxBytesPerStream = AppConstants.PwshMaxOutputBytesPerStream);
}

internal class PwshCommandRunner(
  ISystemEnvironment systemEnvironment,
  ILogger<PwshCommandRunner> logger) : IPwshCommandRunner
{
  private const string ElisionMarker = "\n... output truncated ...\n";
  private const int OutputWidth = 4096;
  private const int TimedOutExitCode = -1;

  private readonly ILogger<PwshCommandRunner> _logger = logger;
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
      // Stopping waits on the pipeline thread, so it goes out on a callback.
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
    TimeSpan timeout,
    Guid executionId,
    CancellationToken cancellationToken,
    int maxBytesPerStream = AppConstants.PwshMaxOutputBytesPerStream)
  {
    var standardOutput = new StringBuilder();
    var standardError = new StringBuilder();
    var host = new PwshExecutionHost(standardOutput, standardError);

    using var runspace = RunspaceFactory.CreateRunspace(host);
    runspace.Open();
    runspace.SessionStateProxy.Path.SetLocation(_systemEnvironment.StartupDirectory);

    // The console default is SilentlyContinue, which drops Write-Information output. A caller with no
    // terminal of its own wants that text back.
    runspace.SessionStateProxy.PSVariable.Set("InformationPreference", "Continue");

    using var powerShell = PowerShell.Create();
    powerShell.Runspace = runspace;
    _running[executionId] = powerShell;

    await ApplyExecutionPolicy(runspace);

    powerShell.AddScript(command);

    PSDataCollection<PSObject> successStream = [];
    var timedOut = false;
    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    timeoutCts.CancelAfter(timeout);

    try
    {
      // The overload that takes an output collection never fills it. The returned one is the stream.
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

    var (stdout, stdoutTruncated) = Truncate(standardOutput.ToString(), maxBytesPerStream);
    var (stderr, stderrTruncated) = Truncate(standardError.ToString(), maxBytesPerStream);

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
  /// Formats the success stream as a console would, so objects arrive as tables.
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
  /// Keeps the head and the tail of an over-long stream, since a table's header and a log's summary are
  /// both things a caller reads.
  /// </summary>
  private static (string Value, bool Truncated) Truncate(string value, int maxBytes)
  {
    if (maxBytes <= 0 || Encoding.UTF8.GetByteCount(value) <= maxBytes)
    {
      return (value, false);
    }

    var contentBudget = maxBytes - Encoding.UTF8.GetByteCount(ElisionMarker);
    var half = contentBudget / 2;
    var head = TakeUtf8Prefix(value, half);
    var tail = TakeUtf8Suffix(value, contentBudget - Encoding.UTF8.GetByteCount(head));

    return ($"{head}{ElisionMarker}{tail}", true);
  }

  /// <summary>
  /// Applies the policy the interactive terminal applies, so a script that runs there runs here too.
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
