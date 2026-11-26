using ControlR.Agent.Common.Services.Pwsh;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;

namespace ControlR.Agent.Common.Services.Scripts;

public interface IScriptDispatchHandler
{
  Task Handle(ScriptDispatchRequestDto request, CancellationToken cancellationToken);
}

/// <summary>
/// Runs a background script the server pushed without waiting for it, under the runner's own timeout,
/// and uploads the result over the signed API. The result is spooled before the first upload so a restart
/// or a transient outage delays it rather than losing it.
/// </summary>
internal class ScriptDispatchHandler(
  IPwshCommandRunner pwshRunner,
  IControlrApi api,
  IScriptResultSpool spool,
  IOptionsAccessor optionsAccessor,
  ILogger<ScriptDispatchHandler> logger) : IScriptDispatchHandler
{
  private readonly IControlrApi _api = api;
  private readonly ILogger<ScriptDispatchHandler> _logger = logger;
  private readonly IOptionsAccessor _optionsAccessor = optionsAccessor;
  private readonly IPwshCommandRunner _pwshRunner = pwshRunner;
  private readonly IScriptResultSpool _spool = spool;

  public async Task Handle(ScriptDispatchRequestDto request, CancellationToken cancellationToken)
  {
    var payload = await Execute(request, cancellationToken);

    var result = new ScriptResultRequestDto(
      _optionsAccessor.DeviceId,
      request.RunId,
      payload.ExitCode,
      payload.Stdout,
      payload.StdoutTruncated,
      payload.Stderr,
      payload.StderrTruncated,
      payload.TimedOut);

    // Persist before the first attempt so a restart or a long outage cannot lose the result. A spool
    // failure must not skip the upload, which is the one path that could still deliver it.
    try
    {
      await _spool.Save(result);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      _logger.LogWarning(ex, "Failed to spool script result {RunId}; attempting direct upload.", request.RunId);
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

  private async Task<PwshExecuteResponseDto> Execute(
    ScriptDispatchRequestDto request,
    CancellationToken cancellationToken)
  {
    try
    {
      // One run is one job on this device, so the run id keys it.
      var outcome = await _pwshRunner.Execute(
        request.Command,
        request.TimeoutSeconds,
        request.RunId,
        cancellationToken);

      return outcome is { IsSuccess: true, Value: { } value } ?
        value :
        new PwshExecuteResponseDto(1, string.Empty, false, "The script failed to run.", false, false);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // A runspace or PowerShell load failure still has to produce a result, or the server learns of it
      // only when the row's deadline passes.
      _logger.LogError(ex, "Script run {RunId} threw before producing a result.", request.RunId);
      return new PwshExecuteResponseDto(1, string.Empty, false, "The script failed to run.", false, false);
    }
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
