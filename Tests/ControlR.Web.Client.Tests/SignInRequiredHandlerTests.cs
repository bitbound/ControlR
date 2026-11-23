using System.Net;
using ControlR.Web.Client.Services;
using Microsoft.AspNetCore.Components;

namespace ControlR.Web.Client.Tests;

/// <summary>
/// The WebAssembly app settles who is signed in once, when the page loads, so a session that has
/// outlived its sign-in cookie goes on rendering as signed in while every call it makes is refused.
/// One refused call has to be enough to send the browser back to sign-in, and it has to happen once
/// however many calls the page had in flight.
/// </summary>
public class SignInRequiredHandlerTests
{
  private const string BrowserOrigin = "https://controlr.example.com/";

  [Fact]
  public async Task SendAsync_MultipleResponsesUnauthorized_NavigatesOnce()
  {
    var navigation = new RecordingNavigationManager();
    using var handler = CreateHandler(HttpStatusCode.Unauthorized, navigation);

    await Task.WhenAll(SendAsync(handler), SendAsync(handler), SendAsync(handler));

    Assert.Single(navigation.Calls);
  }

  [Fact]
  public async Task SendAsync_ResponseForbidden_DoesNotNavigate()
  {
    var navigation = new RecordingNavigationManager();
    using var handler = CreateHandler(HttpStatusCode.Forbidden, navigation);

    using var response = await SendAsync(handler);

    Assert.Empty(navigation.Calls);
  }

  [Fact]
  public async Task SendAsync_ResponseUnauthorized_NavigatesToSignInAndForcesReload()
  {
    var navigation = new RecordingNavigationManager();
    using var handler = CreateHandler(HttpStatusCode.Unauthorized, navigation);

    using var response = await SendAsync(handler);

    var call = Assert.Single(navigation.Calls);
    Assert.StartsWith("Account/Login?returnUrl=", call.Uri, StringComparison.Ordinal);
    Assert.True(call.ForceLoad);
    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
  }

  private static SignInRequiredHandler CreateHandler(HttpStatusCode statusCode, NavigationManager navigation) =>
    new(navigation)
    {
      InnerHandler = new StubHandler(statusCode),
    };

  private static async Task<HttpResponseMessage> SendAsync(SignInRequiredHandler handler)
  {
    using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
    return await invoker.SendAsync(
      new HttpRequestMessage(HttpMethod.Get, $"{BrowserOrigin}api/devices"),
      TestContext.Current.CancellationToken);
  }

  private sealed class RecordingNavigationManager : NavigationManager
  {
    public RecordingNavigationManager()
    {
      Initialize(BrowserOrigin, BrowserOrigin);
    }

    public List<(string Uri, bool ForceLoad)> Calls { get; } = [];

    protected override void NavigateToCore(string uri, NavigationOptions options)
    {
      Calls.Add((uri, options.ForceLoad));
    }
  }

  private sealed class StubHandler(HttpStatusCode statusCode) : HttpMessageHandler
  {
    protected override Task<HttpResponseMessage> SendAsync(
      HttpRequestMessage request,
      CancellationToken cancellationToken) =>
      Task.FromResult(new HttpResponseMessage(statusCode));
  }
}
