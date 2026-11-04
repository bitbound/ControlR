using Microsoft.AspNetCore.SignalR.Client;

namespace ControlR.Mcp;

/// <summary>
/// Holds the server's long-lived SignalR connection to the hub's ViewerHub, authenticated with the
/// same personal access token the REST calls use.
/// </summary>
/// <remarks>
/// This lives only here. Nothing in ControlR's own API client knows about SignalR, and no tool calls
/// through this connection yet, so a hub that cannot be reached must never take the tools with it.
/// </remarks>
public sealed class ViewerHubConnection(ControlRHubConfig config, ILogger<ViewerHubConnection> logger) : BackgroundService
{
  // Matches AppConstants.ViewerHubPath on the hub. That constant lives in ControlR.Libraries.Shared,
  // which this project does not reference, so the route is spelled out here instead.
  private const string ViewerHubPath = "/hubs/viewer";

  private static readonly TimeSpan[] _reconnectDelays = [
    TimeSpan.FromSeconds(2),
    TimeSpan.FromSeconds(5),
    TimeSpan.FromSeconds(10),
    TimeSpan.FromSeconds(30),
  ];

  private readonly ControlRHubConfig _config = config;
  private readonly ILogger<ViewerHubConnection> _logger = logger;

  public HubConnection? Connection { get; private set; }

  public bool IsConnected => Connection?.State == HubConnectionState.Connected;

  public string? ConnectionId => Connection?.ConnectionId;

  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    var hubUri = new Uri(_config.BaseUrl, ViewerHubPath.TrimStart('/'));

    var connection = new HubConnectionBuilder()
      .WithUrl(hubUri, options =>
      {
        // The hub reads the token from this header, exactly as the viewer client does when it is
        // configured for personal access token authentication.
        options.Headers[ControlRHubConfig.PatHeaderName] = _config.PersonalAccessToken;
      })
      .WithAutomaticReconnect()
      .Build();

    connection.Reconnecting += ex =>
    {
      _logger.LogWarning(ex, "ViewerHub connection lost. Reconnecting.");
      return Task.CompletedTask;
    };

    connection.Reconnected += connectionId =>
    {
      _logger.LogInformation("ViewerHub reconnected as {ConnectionId}.", connectionId);
      return Task.CompletedTask;
    };

    connection.Closed += ex =>
    {
      _logger.LogWarning(ex, "ViewerHub connection closed.");
      return Task.CompletedTask;
    };

    Connection = connection;

    using var registration = stoppingToken.Register(() => connection.DisposeAsync().AsTask());

    var attempt = 0;
    while (!stoppingToken.IsCancellationRequested)
    {
      try
      {
        await connection.StartAsync(stoppingToken);

        _logger.LogInformation(
          "ViewerHub connected at {HubUri} as {ConnectionId}.",
          hubUri,
          connection.ConnectionId);

        return;
      }
      catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
      {
        return;
      }
      catch (Exception ex)
      {
        attempt++;
        var delay = _reconnectDelays[Math.Min(attempt - 1, _reconnectDelays.Length - 1)];

        _logger.LogError(
          ex,
          "ViewerHub connect attempt {Attempt} to {HubUri} failed. Retrying in {Delay}.",
          attempt,
          hubUri,
          delay);

        try
        {
          await Task.Delay(delay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
          return;
        }
      }
    }
  }

  public override async Task StopAsync(CancellationToken cancellationToken)
  {
    if (Connection is { } connection)
    {
      await connection.DisposeAsync();
    }

    await base.StopAsync(cancellationToken);
  }
}
