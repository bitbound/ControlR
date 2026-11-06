using ControlR.ApiClient;
using ControlR.Libraries.Api.Contracts.Hubs;
using ControlR.Libraries.Signalr.Client;
using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControlR.Mcp.Tests;

public class ViewerHubConnectionTests
{
  [Fact]
  public async Task ExecuteAsync_ConnectsTheViewerHubWithThePersonalAccessTokenHeader()
  {
    var hub = new RecordingHubConnection();
    var connection = new ViewerHubConnection(hub, HubTestHost.Config(), NullLogger<ViewerHubConnection>.Instance);

    await connection.StartAsync(TestContext.Current.CancellationToken);

    // The host starts ExecuteAsync on the thread pool, so the connect is awaited rather than assumed.
    await hub.ConnectStarted.WaitAsync(TestContext.Current.CancellationToken);

    Assert.Equal(new Uri("https://hub.example.com/hubs/viewer"), hub.ConnectUri);
    Assert.True(hub.AutoRetry);
    Assert.NotNull(hub.Configure);

    // The handshake must present the same header constant the tested web viewer uses, not a literal.
    var options = new HttpConnectionOptions();
    hub.Configure!(options);
    Assert.Equal(HubTestHost.Pat, options.Headers[ControlrApiClientOptions.PersonalAccessTokenHeader]);

    // The lifecycle handlers are subscribed before Connect, so a first-attempt failure is reported.
    Assert.True(hub.HasLifecycleHandlers);

    await connection.StopAsync(TestContext.Current.CancellationToken);
    Assert.True(hub.Disposed);
  }

  [Fact]
  public async Task StopAsync_CancelsTheConnectLoopBeforeDisposingTheConnection()
  {
    var hub = new RecordingHubConnection { BlockConnect = true };
    var connection = new ViewerHubConnection(hub, HubTestHost.Config(), NullLogger<ViewerHubConnection>.Instance);

    await connection.StartAsync(TestContext.Current.CancellationToken);

    // Stop only once the connection loop is actually parked inside Connect, so the asserted order
    // is the shutdown order and not a race against the host starting the loop.
    await hub.ConnectStarted.WaitAsync(TestContext.Current.CancellationToken);
    await connection.StopAsync(TestContext.Current.CancellationToken);

    // DisposeAsync tears down without a token, so it must not run until base.StopAsync has
    // cancelled the token Connect is waiting on. Reverting the order records dispose before cancel.
    Assert.Equal(["connect", "cancel", "dispose"], hub.Calls);
  }

  private sealed class RecordingHubConnection : IHubConnection<IViewerHub>
  {
    private readonly TaskCompletionSource<bool> _connectReleased =
      new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _connectStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<string> Calls { get; } = [];

    public Task ConnectStarted => _connectStarted.Task;

    public Uri? ConnectUri { get; private set; }

    public Action<HttpConnectionOptions>? Configure { get; private set; }

    public bool AutoRetry { get; private set; }

    public bool Disposed { get; private set; }

    public bool BlockConnect { get; init; }

    public bool HasLifecycleHandlers => Reconnecting is not null && Reconnected is not null && Closed is not null;

    public bool HasConnectThrewHandler => ConnectThrew is not null;

    public event Func<Exception?, Task>? Closed;

    public event Func<Exception, Task>? ConnectThrew;

    public event Func<string?, Task>? Reconnected;

    public event Func<Exception?, Task>? Reconnecting;

    public string? ConnectionId => "test-connection";

    public HubConnectionState ConnectionState => HubConnectionState.Disconnected;

    public bool IsConnected => false;

    public IViewerHub Server => throw new NotSupportedException();

    public Task<bool> Connect(
      Uri hubEndpoint,
      bool autoRetry,
      Action<HttpConnectionOptions>? configure,
      CancellationToken cancellationToken)
    {
      Calls.Add("connect");
      ConnectUri = hubEndpoint;
      AutoRetry = autoRetry;
      Configure = configure;
      _connectStarted.TrySetResult();

      if (!BlockConnect)
      {
        return Task.FromResult(true);
      }

      cancellationToken.Register(() =>
      {
        Calls.Add("cancel");
        _connectReleased.TrySetResult(false);
      });
      return _connectReleased.Task;
    }

    public Task Send(string methodName, object?[] args, CancellationToken cancellationToken)
    {
      return Task.CompletedTask;
    }

    public Task WaitForConnected(CancellationToken cancellationToken)
    {
      return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
      Calls.Add("dispose");
      Disposed = true;
      return ValueTask.CompletedTask;
    }
  }
}
