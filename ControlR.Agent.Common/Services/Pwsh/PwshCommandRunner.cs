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
  private static readonly TimeSpan _stopDeadline = TimeSpan.FromSeconds(5);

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
      // Stopping waits on the pipeline thread, so it goes out on a callback. EndStop is guarded because it can throw if the instance is disposed underneath the stop.
      powerShell.BeginStop(
        asyncResult =>
        {
          try
          {
            powerShell.EndStop(asyncResult);
          }
          catch (Exception ex)
          {
            _logger.LogWarning(ex, "Failed to end the stopped PowerShell invocation.");
          }
        },
        null);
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

    Runspace? runspace = null;
    PowerShell? powerShell = null;

    // Dispose waits on the pipeline thread while the invocation is running or stopping.
    var stopCompleted = true;

    try
    {
      runspace = RunspaceFactory.CreateRunspace(host);
      runspace.Open();
      runspace.SessionStateProxy.Path.SetLocation(_systemEnvironment.StartupDirectory);

      // The console default is SilentlyContinue, which drops Write-Information output. A caller with no
      // terminal of its own wants that text back.
      runspace.SessionStateProxy.PSVariable.Set("InformationPreference", "Continue");

      powerShell = PowerShell.Create();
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
        stopCompleted = await TryStop(powerShell);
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

      // Render invokes a second pipeline into the runspace, which only works once the timed-out one is done.
      if (stopCompleted)
      {
        standardOutput.Append(Render(runspace, successStream));
      }

      // The parked pipeline thread can still write to the error stream.
      if (stopCompleted)
      {
        AppendErrorStream(powerShell, standardError);
      }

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
    finally
    {
      // A throw before the inner try leaves the entry registered against the disposed instance below.
      _running.TryRemove(executionId, out _);

      if (stopCompleted)
      {
        powerShell?.Dispose();
        runspace?.Dispose();
      }
      else if (powerShell is not null && runspace is not null)
      {
        AbandonPipeline(powerShell, runspace, executionId);
      }
    }
  }

  private static void AppendErrorStream(PowerShell powerShell, StringBuilder standardError)
  {
    foreach (var errorRecord in powerShell.Streams.Error)
    {
      standardError.AppendLine(errorRecord.ToString());
    }
  }

  private static bool IsSurrogatePairAt(string value, int index) =>
    index + 1 < value.Length
    && char.IsHighSurrogate(value[index])
    && char.IsLowSurrogate(value[index + 1]);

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
    var bytes = 0;
    var chars = 0;
    // A codepoint is at most two UTF-16 units and at least one byte, so the cut is always within reach.
    var charLimit = Math.Min(value.Length, maxBytes);
    while (chars < charLimit)
    {
      var (sequenceBytes, sequenceChars) = Utf8LengthAt(value, chars);
      if (bytes + sequenceBytes > maxBytes)
      {
        break;
      }

      bytes += sequenceBytes;
      chars += sequenceChars;
    }

    return chars == value.Length ? value : value.Substring(0, chars);
  }

  private static string TakeUtf8Suffix(string value, int maxBytes)
  {
    var bytes = 0;
    var start = value.Length;
    // A codepoint is at least one byte, so a byte-bounded tail never reaches past this many characters.
    var floor = Math.Max(0, value.Length - maxBytes);
    while (start > floor)
    {
      var (sequenceBytes, sequenceChars) = Utf8LengthEndingAt(value, start);
      if (bytes + sequenceBytes > maxBytes)
      {
        break;
      }

      bytes += sequenceBytes;
      start -= sequenceChars;
    }

    return start == 0 ? value : value.Substring(start);
  }

  /// <summary>
  /// Keeps the head and the tail of an over-long stream, since a table's header and a log's summary are
  /// both things a caller reads.
  /// </summary>
  private static (string Value, bool Truncated) Truncate(string value, int maxBytes)
  {
    if (Encoding.UTF8.GetByteCount(value) <= maxBytes)
    {
      return (value, false);
    }

    var contentBudget = maxBytes - Encoding.UTF8.GetByteCount(ElisionMarker);
    var half = contentBudget / 2;
    var head = TakeUtf8Prefix(value, half);
    var tail = TakeUtf8Suffix(value, contentBudget - Encoding.UTF8.GetByteCount(head));

    return ($"{head}{ElisionMarker}{tail}", true);
  }

  // Measures whole codepoints so a cut lands nowhere inside a surrogate pair or a multi-byte sequence.
  private static (int Utf8Bytes, int Chars) Utf8LengthAt(string value, int index)
  {
    var charCount = IsSurrogatePairAt(value, index) ? 2 : 1;
    return (Encoding.UTF8.GetByteCount(value.AsSpan(index, charCount)), charCount);
  }

  private static (int Utf8Bytes, int Chars) Utf8LengthEndingAt(string value, int end)
  {
    var pairStarts = end >= 2 && IsSurrogatePairAt(value, end - 2);
    return Utf8LengthAt(value, pairStarts ? end - 2 : end - 1);
  }

  private void AbandonPipeline(PowerShell powerShell, Runspace runspace, Guid executionId)
  {
    _logger.LogWarning(
      "Run {RunId} did not stop within {StopDeadline}, so its runspace goes to a cleanup thread.",
      executionId,
      _stopDeadline);

    // The blocked disposal needs a thread of its own rather than a pooled one.
    _ = Task.Factory.StartNew(
      () =>
      {
        powerShell.Dispose();
        runspace.Dispose();
      },
      CancellationToken.None,
      TaskCreationOptions.LongRunning,
      TaskScheduler.Default);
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

  private async Task<bool> TryStop(PowerShell powerShell)
  {
    var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    void OnStopped(IAsyncResult asyncResult)
    {
      try
      {
        powerShell.EndStop(asyncResult);
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Failed to end the stopped PowerShell invocation.");
      }

      stopped.TrySetResult();
    }

    try
    {
      // A script parked in an in-process wait never lets the pipeline thread finish, so the stop is bounded.
      powerShell.BeginStop(OnStopped, null);
    }
    catch (ObjectDisposedException)
    {
      return true;
    }

    try
    {
      await stopped.Task.WaitAsync(_stopDeadline);
      return true;
    }
    catch (TimeoutException)
    {
      return false;
    }
  }
}
