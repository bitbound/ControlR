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
/// Runs a background script the server pushed without waiting for it. Acknowledges receipt over the hub,
/// executes the script under the runner's own timeout, and uploads the result over the signed API. The
/// result is spooled before the first upload so a restart or a transient outage delays it rather than
/// losing it.
/// </summary>
internal class ScriptDispatchHandler(
  IHubConnection<IAgentHub> hubConnection,
  IPwshCommandRunner pwshRunner,
  IControlrApi api,
  IScriptResultSpool spool,
  IOptionsAccessor optionsAccessor,
  ILogger<ScriptDispatchHandler> logger) : IScriptDispatchHandler
{
  private readonly IControlrApi _api = api;
  private readonly IHubConnection<IAgentHub> _hubConnection = hubConnection;
  private readonly ILogger<ScriptDispatchHandler> _logger = logger;
  private readonly IOptionsAccessor _optionsAccessor = optionsAccessor;
  private readonly IPwshCommandRunner _pwshRunner = pwshRunner;
  private readonly IScriptResultSpool _spool = spool;

  public async Task Handle(ScriptDispatchRequestDto request, CancellationToken cancellationToken)
  {
    var deviceId = _optionsAccessor.DeviceId;
    var executionId = ScriptExecutionIds.For(request.RunId, deviceId);

    try
    {
      var ack = await _hubConnection.Server.AcknowledgeScriptDispatch(
        new ScriptDispatchAckDto(deviceId, request.RunId, executionId));
      if (!ack.IsSuccess)
      {
        _logger.LogWarning(
          "Script dispatch {ExecutionId} was not acknowledged: {Reason}", executionId, ack.Reason);
      }
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // The script still runs. If the ack never lands, the server's ack sweep expires the dispatch.
      _logger.LogWarning(ex, "Failed to acknowledge script dispatch {ExecutionId}.", executionId);
    }

    var payload = await Execute(request, executionId, cancellationToken);

    var result = new ScriptResultRequestDto(
      deviceId,
      request.RunId,
      executionId,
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
      _logger.LogWarning(ex, "Failed to spool script result {ExecutionId}; attempting direct upload.", executionId);
    }

    try
    {
      var response = await _api.Agent.ScriptResults.UploadScriptResult(result, cancellationToken);
      if (response.IsSuccess)
      {
        TryRemoveSpooled(result.ExecutionId);
      }
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      _logger.LogWarning(
        ex,
        "Script result upload for execution {ExecutionId} failed; it stays spooled for retry.",
        result.ExecutionId);
    }
  }

  private async Task<PwshExecuteResponseDto> Execute(
    ScriptDispatchRequestDto request,
    Guid executionId,
    CancellationToken cancellationToken)
  {
    try
    {
      var outcome = await _pwshRunner.Execute(
        request.Command,
        request.TimeoutSeconds,
        executionId,
        cancellationToken);

      return outcome is { IsSuccess: true, Value: { } value } ?
        value :
        new PwshExecuteResponseDto(1, string.Empty, false, "The script failed to run.", false, false);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // A runspace or PowerShell load failure still has to produce a result, or the server learns of it
      // only from the deadline sweep.
      _logger.LogError(ex, "Script execution {ExecutionId} threw before producing a result.", executionId);
      return new PwshExecuteResponseDto(1, string.Empty, false, "The script failed to run.", false, false);
    }
  }

  private void TryRemoveSpooled(Guid executionId)
  {
    // The upload already succeeded. A cleanup failure is logged on its own so it is not mistaken for a
    // failed upload, and the retry worker may re-upload an already-accepted result harmlessly.
    try
    {
      _spool.Remove(executionId);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Uploaded script result {ExecutionId} but could not remove its spooled copy.", executionId);
    }
  }
}
