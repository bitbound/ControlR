using ControlR.Agent.Common.Services.Pwsh;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;

namespace ControlR.Agent.Common.Services.Scripts;

public interface IScriptDispatchHandler
{
  Task Handle(ScriptJob job, CancellationToken cancellationToken);
}

/// <summary>
/// Runs one queued background script and uploads its result over the signed API. A job whose cutoff has
/// already passed is reported as Expired without running. The result is spooled before the first upload
/// so a restart or a transient outage delays it rather than losing it.
/// </summary>
internal class ScriptDispatchHandler(
  IPwshCommandRunner pwshRunner,
  IControlrApi api,
  IScriptResultSpool spool,
  IOptionsAccessor optionsAccessor,
  TimeProvider timeProvider,
  ILogger<ScriptDispatchHandler> logger) : IScriptDispatchHandler
{
  private readonly IControlrApi _api = api;
  private readonly ILogger<ScriptDispatchHandler> _logger = logger;
  private readonly IOptionsAccessor _optionsAccessor = optionsAccessor;
  private readonly IPwshCommandRunner _pwshRunner = pwshRunner;
  private readonly IScriptResultSpool _spool = spool;
  private readonly TimeProvider _timeProvider = timeProvider;

  public async Task Handle(ScriptJob job, CancellationToken cancellationToken)
  {
    var now = _timeProvider.GetUtcNow();

    var result = now >= job.CutoffAt
      ? new ScriptResultRequestDto(
        _optionsAccessor.DeviceId,
        job.Request.RunId,
        ScriptRunResultStatus.Expired,
        null,
        string.Empty,
        false,
        string.Empty,
        false)
      : await Execute(job.Request, RemainingBudget(job, now), cancellationToken);

    // Persist before the first attempt so a restart or a long outage cannot lose the result. A spool
    // failure must not skip the upload, which is the one path that could still deliver it.
    try
    {
      await _spool.Save(result);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      _logger.LogWarning(ex, "Failed to spool script result {RunId}; attempting direct upload.", result.RunId);
    }

    try
    {
      var response = await _api.Agent.ScriptResults.UploadScriptResult(result, cancellationToken);
      if (response.IsSuccess)
      {
        TryRemoveSpooled(result.RunId);
      }
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      _logger.LogWarning(
        ex,
        "Script result upload for run {RunId} failed; it stays spooled for retry.",
        result.RunId);
    }
  }

  /// <summary>
  /// How long the script may still run. The author's limit and the dispatch window both bound it, and the
  /// earlier wins, so time spent waiting behind other jobs shortens the run rather than extending it past
  /// what the server still has room for.
  /// </summary>
  private static TimeSpan RemainingBudget(ScriptJob job, DateTimeOffset now)
  {
    var remaining = job.CutoffAt - now;
    return job.Request.Timeout < remaining ? job.Request.Timeout : remaining;
  }

  private async Task<ScriptResultRequestDto> Execute(
    ScriptDispatchRequestDto request,
    TimeSpan timeout,
    CancellationToken cancellationToken)
  {
    PwshExecuteResponseDto payload;

    try
    {
      // One run is one job on this device, so the run id keys it.
      var outcome = await _pwshRunner.Execute(
        request.Command,
        timeout,
        request.RunId,
        cancellationToken);

      payload = outcome is { IsSuccess: true, Value: { } value } ?
        value :
        new PwshExecuteResponseDto(1, string.Empty, false, "The script failed to run.", false, false);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // A runspace or PowerShell load failure still has to produce a result, or the server learns of it
      // only when the row's deadline passes.
      _logger.LogError(ex, "Script run {RunId} threw before producing a result.", request.RunId);
      payload = new PwshExecuteResponseDto(1, string.Empty, false, "The script failed to run.", false, false);
    }

    var status = payload.TimedOut ? ScriptRunResultStatus.TimedOut :
      payload.ExitCode == 0 ? ScriptRunResultStatus.Succeeded :
      ScriptRunResultStatus.Failed;

    return new ScriptResultRequestDto(
      _optionsAccessor.DeviceId,
      request.RunId,
      status,
      payload.ExitCode,
      payload.Stdout,
      payload.StdoutTruncated,
      payload.Stderr,
      payload.StderrTruncated);
  }

  private void TryRemoveSpooled(Guid runId)
  {
    // The upload already succeeded. A cleanup failure is logged on its own so it is not mistaken for a
    // failed upload, and the retry worker may re-upload an already-accepted result harmlessly.
    try
    {
      _spool.Remove(runId);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Uploaded script result {RunId} but could not remove its spooled copy.", runId);
    }
  }
}