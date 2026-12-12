using Microsoft.Extensions.Hosting;

namespace ControlR.Agent.Common.Services;

internal class AgentHeartbeatTimer(
  TimeProvider timeProvider,
  ISystemEnvironment systemEnvironment,
  IAgentAuthenticator authenticator,
  ILogger<AgentHeartbeatTimer> logger) : BackgroundService
{
  private readonly IAgentAuthenticator _authenticator = authenticator;
  private readonly ILogger<AgentHeartbeatTimer> _logger = logger;
  private readonly ISystemEnvironment _systemEnvironment = systemEnvironment;
  private readonly TimeProvider _timeProvider = timeProvider;

  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    var delayTime = _systemEnvironment.IsDebug
      ? TimeSpan.FromSeconds(10)
      : TimeSpan.FromMinutes(5);

    using var timer = new PeriodicTimer(delayTime, _timeProvider);
    try
    {
      while (await timer.WaitForNextTickAsync(stoppingToken))
      {
        try
        {
          await _authenticator.SendHeartbeat(cancellationToken: stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
          // The outer catch reports shutdown cancellation as the clean shutdown it is.
          throw;
        }
        catch (Exception ex)
        {
          _logger.LogError(ex, "Error while sending agent heartbeat.");
        }
      }
    }
    catch (OperationCanceledException)
    {
      _logger.LogInformation("Heartbeat aborted. Application shutting down.");
    }
  }
}
