using System.Net;
using System.Security.Cryptography;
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
  private static readonly TimeSpan _maxRetryDelay = TimeSpan.FromSeconds(180);
  private static readonly TimeSpan _maxRetryJitter = TimeSpan.FromSeconds(20);
  private static readonly TimeSpan _retryInterval = TimeSpan.FromSeconds(30);

  private readonly IControlrApi _api = api;
  private readonly ILogger<ScriptResultSpoolRetryService> _logger = logger;
  private readonly IScriptResultSpool _spool = spool;
  private int _consecutiveFailedPasses;

  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    while (!stoppingToken.IsCancellationRequested)
    {
      try
      {
        var failedPass = await Drain(stoppingToken);
        _consecutiveFailedPasses = failedPass ? _consecutiveFailedPasses + 1 : 0;
        await Task.Delay(GetPassDelay(), stoppingToken);
      }
      catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
      {
        break;
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "Unexpected error draining the script result spool. Backing off.");
        _consecutiveFailedPasses++;
        await Task.Delay(GetPassDelay(), stoppingToken).IgnoreOperationCanceledException();
      }
    }
  }

  private async Task<bool> Drain(CancellationToken cancellationToken)
  {
    var failedPass = false;
    foreach (var result in await _spool.LoadPending(cancellationToken))
    {
      try
      {
        var response = await _api.Agent.ScriptResults.UploadScriptResult(result, cancellationToken);
        if (response.IsSuccess)
        {
          _spool.Remove(result.RunId);
        }
        else if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.RequestEntityTooLarge)
        {
          // A permanent refusal (gone run, mismatched device or body) will never succeed on retry. Drop
          // it rather than re-upload it every interval for the life of the agent.
          _logger.LogWarning(
            "Dropping spooled script result {RunId}; the server refused it with {StatusCode}.",
            result.RunId, response.StatusCode);
          _spool.Remove(result.RunId);
        }
        else
        {
          failedPass = true;
        }
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        _logger.LogWarning(ex, "Spooled script result {RunId} upload failed; will retry.", result.RunId);
        failedPass = true;
      }
    }

    return failedPass;
  }

  private TimeSpan GetPassDelay()
  {
    // The growing formula yields zero at a zero counter, so a resolved or empty pass keeps the standing interval.
    if (_consecutiveFailedPasses == 0)
    {
      return _retryInterval;
    }

    var waitSeconds = Math.Max(
      _retryInterval.TotalSeconds,
      Math.Min(Math.Pow(_consecutiveFailedPasses, 2), _maxRetryDelay.TotalSeconds));
    var jitterMs = RandomNumberGenerator.GetInt32(0, (int)_maxRetryJitter.TotalMilliseconds);
    return TimeSpan.FromSeconds(waitSeconds) + TimeSpan.FromMilliseconds(jitterMs);
  }
}
