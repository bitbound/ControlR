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
  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    var hubUri = new Uri(config.BaseUrl, AppConstants.ViewerHubPath.TrimStart('/'));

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

  public override async Task StopAsync(CancellationToken cancellationToken)
  {
    await hubConnection.DisposeAsync();
    await base.StopAsync(cancellationToken);
  }
}
