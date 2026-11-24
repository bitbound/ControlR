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
/// upload retries on a transient failure so a network blip does not lose the result.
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
      await _hubConnection.Server.AcknowledgeScriptDispatch(
        new ScriptDispatchAckDto(deviceId, request.RunId, executionId));
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // The script still runs. If the ack never lands, the server's ack sweep expires the dispatch.
      _logger.LogWarning(ex, "Failed to acknowledge script dispatch {ExecutionId}.", executionId);
    }

    var outcome = await _pwshRunner.Execute(
      request.Command,
      request.TimeoutSeconds,
      executionId,
      cancellationToken);

    var payload = outcome is { IsSuccess: true, Value: { } value } ?
      value :
      new PwshExecuteResponseDto(1, string.Empty, false, "The script failed to run.", false, false);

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

    // Persist before the first attempt so a restart or a long outage cannot lose the result. The retry
    // worker drains whatever the upload leaves behind.
    await _spool.Save(result, cancellationToken);

    try
    {
      var response = await _api.Agent.ScriptResults.UploadScriptResult(result, cancellationToken);
      if (response.IsSuccess)
      {
        _spool.Remove(result.ExecutionId);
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
}