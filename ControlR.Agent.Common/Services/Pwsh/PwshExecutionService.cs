using System.ComponentModel;
using System.Diagnostics;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;
using ControlR.Libraries.Shared.Services.Processes;

namespace ControlR.Agent.Common.Services.Pwsh;

/// <summary>
/// Runs one PowerShell command to completion outside the interactive terminal and returns its exit
/// code, captured output streams, and whether it hit the caller's timeout. Kept separate from the
/// hub-backed <c>TerminalSession</c>, which streams to a viewer and has no per-command exit code.
/// </summary>
public interface IPwshExecutionService
{
  Task<Result<PwshExecuteResponseDto>> Execute(
    string command,
    int timeoutSeconds,
    CancellationToken cancellationToken);
}

internal class PwshExecutionService(
  IProcessManager processManager,
  ISystemEnvironment systemEnvironment,
  ILogger<PwshExecutionService> logger) : IPwshExecutionService
{
  private const int KillGraceSeconds = 5;

  private readonly ILogger<PwshExecutionService> _logger = logger;
  private readonly IProcessManager _processManager = processManager;
  private readonly ISystemEnvironment _systemEnvironment = systemEnvironment;

  public async Task<Result<PwshExecuteResponseDto>> Execute(
    string command,
    int timeoutSeconds,
    CancellationToken cancellationToken)
  {
    if (string.IsNullOrWhiteSpace(command))
    {
      return Result.Fail<PwshExecuteResponseDto>("A command is required.");
    }

    IProcess? process = null;

    foreach (var shell in GetShellCandidates())
    {
      try
      {
        process = _processManager.Start(BuildStartInfo(shell, command));
      }
      catch (Win32Exception)
      {
        // The shell is not installed under this name. Try the next candidate.
        continue;
      }

      if (process is not null)
      {
        break;
      }
    }

    if (process is null)
    {
      _logger.LogWarning("No PowerShell executable could be started on the device.");
      return Result.Fail<PwshExecuteResponseDto>("PowerShell is not available on this device.");
    }

    using (process)
    {
      // Drain both streams before waiting, so a child that fills a pipe buffer cannot block on a
      // write while the parent waits for exit. The reads ride the caller's token, not the timeout,
      // so a timeout that kills the child still lets the buffers flush.
      var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
      var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

      var timedOut = false;
      using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
      timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

      try
      {
        await process.WaitForExitAsync(timeoutCts.Token);
      }
      catch (OperationCanceledException)
      {
        timedOut = true;
        KillTree(process);
      }

      var stdout = await ReadToEnd(stdoutTask);
      var stderr = await ReadToEnd(stderrTask);

      var exitCode = timedOut ? -1 : ReadExitCode(process);

      return Result.Ok(new PwshExecuteResponseDto(exitCode, stdout, stderr, timedOut));
    }
  }

  private static void KillTree(IProcess process)
  {
    try
    {
      process.Kill(entireProcessTree: true);

      using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(KillGraceSeconds));
      process.WaitForExitAsync(grace.Token).GetAwaiter().GetResult();
    }
    catch (Exception)
    {
      // A process that will not die is not worth failing the whole request over.
    }
  }

  private static int ReadExitCode(IProcess process)
  {
    try
    {
      return process.HasExited ? process.ExitCode : 0;
    }
    catch (Exception)
    {
      return 0;
    }
  }

  private static async Task<string> ReadToEnd(Task<string> readTask)
  {
    try
    {
      return await readTask;
    }
    catch (OperationCanceledException)
    {
      return string.Empty;
    }
  }

  private ProcessStartInfo BuildStartInfo(string fileName, string command)
  {
    var startInfo = new ProcessStartInfo
    {
      FileName = fileName,
      WorkingDirectory = _systemEnvironment.StartupDirectory,
      UseShellExecute = false,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      CreateNoWindow = true
    };

    startInfo.ArgumentList.Add("-NoProfile");
    startInfo.ArgumentList.Add("-NonInteractive");

    if (_systemEnvironment.IsWindows())
    {
      startInfo.ArgumentList.Add("-ExecutionPolicy");
      startInfo.ArgumentList.Add("Bypass");
    }

    startInfo.ArgumentList.Add("-Command");
    startInfo.ArgumentList.Add(command);

    return startInfo;
  }

  /// <summary>
  /// PowerShell 7 (<c>pwsh</c>) where it is installed, falling back to Windows PowerShell on Windows.
  /// </summary>
  private IEnumerable<string> GetShellCandidates()
  {
    yield return "pwsh";

    if (_systemEnvironment.IsWindows())
    {
      var systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
      yield return Path.Combine(systemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    }
  }
}
