using System.Net;
using Microsoft.Extensions.Hosting;

namespace ControlR.Agent.Common.Services.Scripts;

/// <summary>
/// Uploads spooled script results until the server acknowledges them. A result the handler could not
/// upload, or one left behind by a restart, is retried here on a timer so a transient outage costs a delay
/// rather than the result.
/// </summary>
internal class ScriptResultSpoolRetryService(
  IScriptResultSpool spool,
  IControlrApi api,
  ILogger<ScriptResultSpoolRetryService> logger) : BackgroundService
{
  private static readonly TimeSpan _retryInterval = TimeSpan.FromSeconds(30);

  private readonly IControlrApi _api = api;
  private readonly ILogger<ScriptResultSpoolRetryService> _logger = logger;
  private readonly IScriptResultSpool _spool = spool;

  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    while (!stoppingToken.IsCancellationRequested)
    {
      try
      {
        await Drain(stoppingToken);
        await Task.Delay(_retryInterval, stoppingToken);
      }
      catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
      {
        break;
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "Unexpected error draining the script result spool. Backing off.");
        await Task.Delay(_retryInterval, stoppingToken).IgnoreOperationCanceledException();
      }
    }
  }

  private async Task Drain(CancellationToken cancellationToken)
  {
    foreach (var result in await _spool.LoadPending(cancellationToken))
    {
      try
      {
        var response = await _api.Agent.ScriptResults.UploadScriptResult(result, cancellationToken);
        if (response.IsSuccess)
        {
          _spool.Remove(result.ExecutionId);
        }
        else if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
          // A permanent refusal (gone run, mismatched device or body) will never succeed on retry. Drop
          // it rather than re-upload it every interval for the life of the agent.
          _logger.LogWarning(
            "Dropping spooled script result {ExecutionId}; the server refused it with {StatusCode}.",
            result.ExecutionId, response.StatusCode);
          _spool.Remove(result.ExecutionId);
        }
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        _logger.LogWarning(ex, "Spooled script result {ExecutionId} upload failed; will retry.", result.ExecutionId);
      }
    }
  }
}