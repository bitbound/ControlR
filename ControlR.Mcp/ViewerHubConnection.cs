using ControlR.ApiClient;
using ControlR.Libraries.Api.Contracts.Hubs;
using ControlR.Libraries.Shared.Constants;
using ControlR.Libraries.Signalr.Client;

namespace ControlR.Mcp;

/// <summary>
/// Keeps the server's long-lived SignalR connection to the hub's ViewerHub open, authenticated with
/// the same personal access token the REST calls use.
/// </summary>
public sealed class ViewerHubConnection(
  IHubConnection<IViewerHub> hubConnection,
  ControlRHubConfig config,
  ILogger<ViewerHubConnection> logger) : BackgroundService
{
  public override async Task StopAsync(CancellationToken cancellationToken)
  {
    // base.StopAsync cancels the token Connect waits on, so it must run before the tokenless
    // teardown inside DisposeAsync.
    await base.StopAsync(cancellationToken);
    await hubConnection.DisposeAsync();
  }

  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    var hubUri = new Uri(config.BaseUrl, AppConstants.ViewerHubPath.TrimStart('/'));

    // Subscribed before Connect because the shared connection re-attaches its handlers on every
    // retry-loop attempt, so a late subscription can miss a first-attempt failure.
    hubConnection.Reconnecting += ex =>
    {
      logger.LogWarning(ex, "ViewerHub connection lost. Reconnecting.");
      return Task.CompletedTask;
    };
    hubConnection.Reconnected += connectionId =>
    {
      logger.LogInformation("ViewerHub reconnected as {ConnectionId}.", connectionId);
      return Task.CompletedTask;
    };
    hubConnection.Closed += ex =>
    {
      logger.LogWarning(ex, "ViewerHub connection closed.");
      return Task.CompletedTask;
    };

    try
    {
      await hubConnection.Connect(
        hubUri,
        autoRetry: true,
        configure: options => options.Headers[ControlrApiClientOptions.PersonalAccessTokenHeader] =
          config.PersonalAccessToken,
        cancellationToken: stoppingToken);

      logger.LogInformation("ViewerHub connected at {HubUri} as {ConnectionId}.", hubUri, hubConnection.ConnectionId);
    }
    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
    {
      // The host is shutting down while the connection loop was still waiting to connect.
    }
  }
}
