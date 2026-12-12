using Microsoft.Extensions.Hosting;

namespace ControlR.Agent.Common.Services.Scripts;

/// <summary>
/// Runs the background scripts dispatched to this device. Two at a time, so a device is never asked to run
/// an unbounded number of PowerShell runspaces at once.
/// </summary>
internal class ScriptDispatchWorker(
  IScriptDispatchQueue queue,
  IScriptDispatchHandler handler,
  IScriptDispatchPuller puller,
  ILogger<ScriptDispatchWorker> logger) : BackgroundService
{
  private const int MaxConcurrentJobs = 2;

  private readonly IScriptDispatchHandler _handler = handler;
  private readonly ILogger<ScriptDispatchWorker> _logger = logger;
  private readonly IScriptDispatchPuller _puller = puller;
  private readonly IScriptDispatchQueue _queue = queue;

  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    var workers = Enumerable
      .Range(0, MaxConcurrentJobs)
      .Select(_ => Drain(stoppingToken))
      .ToArray();

    await Task.WhenAll(workers);
  }

  private async Task Drain(CancellationToken stoppingToken)
  {
    await foreach (var job in _queue.ReadAll(stoppingToken))
    {
      var acted = true;
      try
      {
        // Not tied to stoppingToken. A shutdown must not be reported as a script timeout, and the upload
        // of a finished result must not be cancelled mid-flight. The spool preserves the result across a
        // restart, and the server's deadline ends a script that shutdown cut short.
        acted = await _handler.Handle(job, CancellationToken.None);
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "Background script dispatch for run {RunId} failed.", job.Request.RunId);
      }
      finally
      {
        if (!acted)
        {
          _queue.Refuse(job.Request.RunId);
        }

        _queue.Complete(job.Request.RunId);

        // Re-pulling here is what lets a row declined as schedule-busy land once the schedule frees.
        await _puller.Pull(stoppingToken);
      }
    }
  }
}
