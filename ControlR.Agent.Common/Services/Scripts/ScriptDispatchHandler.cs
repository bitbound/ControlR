using ControlR.Agent.Common.Services.Pwsh;
using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;

namespace ControlR.Agent.Common.Services.Scripts;

public interface IScriptDispatchHandler
{
  Task Handle(ScriptJob job, CancellationToken cancellationToken);
}

/// <summary>
/// Runs one queued background script and uploads its result over the signed API. The run is recorded in
/// the durable ledger before execution, and a job whose cutoff has passed is reported as Expired without
/// running.
/// </summary>
internal class ScriptDispatchHandler(
  IPwshCommandRunner pwshRunner,
  IControlrApi api,
  IScriptResultSpool spool,
  IScriptRunLedger ledger,
  IOptionsAccessor optionsAccessor,
  TimeProvider timeProvider,
  ILogger<ScriptDispatchHandler> logger) : IScriptDispatchHandler
{
  private readonly IControlrApi _api = api;
  private readonly IScriptRunLedger _ledger = ledger;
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
      : await ExecuteMarked(job, now, cancellationToken);

    // Persist before the first attempt. A spool failure must not skip the upload, which is the only path
    // that can still deliver the result.
    var spoolWriteSucceeded = false;
    try
    {
      await _spool.Save(result);
      spoolWriteSucceeded = true;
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
      if (spoolWriteSucceeded)
      {
        _logger.LogWarning(
          ex,
          "Script result upload for run {RunId} failed; it stays spooled for retry.",
          result.RunId);
      }
      else
      {
        _logger.LogError(
          ex,
          "Script result for run {RunId} was not spooled and its upload failed. The result is lost, and the run will end as TimedOut on the server.",
          result.RunId);
      }
    }
  }

  /// <summary>
  /// How long the script may still run. The earlier of the author's limit and the remaining dispatch
  /// window wins, so waiting behind other jobs shortens the run rather than extending the window.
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
      // One run is one job on this device, so the run id keys it. The bound is the width of the column
      // that stores this result, because it goes up over the signed API rather than a hub message.
      var outcome = await _pwshRunner.Execute(
        request.Command,
        timeout,
        request.RunId,
        cancellationToken,
        maxBytesPerStream: DtoLimits.ScriptResultOutputMaxLength);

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

  private async Task<ScriptResultRequestDto> ExecuteMarked(
    ScriptJob job,
    DateTimeOffset now,
    CancellationToken cancellationToken)
  {
    try
    {
      await _ledger.MarkStarted(job.Request.RunId);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // Without the durable marker a crash could run this job twice, so it is refused rather than risked.
      _logger.LogError(ex, "Could not record script run {RunId} before executing; it will not run.", job.Request.RunId);
      var reason = _ledger.HasStarted(job.Request.RunId)
        ? "The agent started this run before a restart and will not run it again."
        : "The agent could not record the run before executing, so it was not run.";
      return new ScriptResultRequestDto(
        _optionsAccessor.DeviceId,
        job.Request.RunId,
        ScriptRunResultStatus.Failed,
        null,
        string.Empty,
        false,
        reason,
        false);
    }

    return await Execute(job.Request, RemainingBudget(job, now), cancellationToken);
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
