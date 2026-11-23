using System.Net;

namespace ControlR.Web.Client.Services;

/// <summary>
/// A browser keeps rendering as signed in after its sign-in cookie has died, because the WebAssembly
/// app fixes its view of the user at load. Every call made from then on answers 401, which each page
/// reports as its own unrelated failure. The first such answer sends the browser back to the sign-in
/// page, where the server repeats whatever checks decided the person may be here.
/// </summary>
public sealed class SignInRequiredHandler(NavigationManager navigationManager) : DelegatingHandler
{
  private int _navigated;

  protected override async Task<HttpResponseMessage> SendAsync(
    HttpRequestMessage request,
    CancellationToken cancellationToken)
  {
    var response = await base.SendAsync(request, cancellationToken);

    // A page fires several calls at once, so the burst must produce one trip rather than several.
    if (response.StatusCode != HttpStatusCode.Unauthorized
        || Interlocked.Exchange(ref _navigated, 1) != 0)
    {
      return response;
    }

    navigationManager.NavigateTo(
      $"Account/Login?returnUrl={Uri.EscapeDataString(navigationManager.Uri)}",
      forceLoad: true);

    return response;
  }
}
