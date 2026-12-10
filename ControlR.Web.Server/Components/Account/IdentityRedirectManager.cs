using System.Diagnostics;
using Microsoft.AspNetCore.Components;

namespace ControlR.Web.Server.Components.Account;

internal sealed class IdentityRedirectManager(NavigationManager navigationManager)
{
  public const string StatusCookieName = "Identity.StatusMessage";

  private static readonly CookieBuilder _statusCookieBuilder = new()
  {
    SameSite = SameSiteMode.Strict,
    HttpOnly = true,
    IsEssential = true,
    MaxAge = TimeSpan.FromSeconds(5),
  };

  private string CurrentPath => navigationManager.ToAbsoluteUri(navigationManager.Uri).GetLeftPart(UriPartial.Path);

  // Identity framework relies on `NavigateTo` throwing in some scenarios, so we can't catch it.
  // This attribute makes it so the debugger won't break when it happens.
  [DebuggerNonUserCode]
  public void RedirectTo(string? uri)
  {
    uri ??= "";

    // The URI can come from a "returnUrl" query string parameter, which anyone can set in a link to
    // the app. Resolve it to an absolute URI and only use it if it is within the app; anything else
    // lands on the app root. Taken from the current ASP.NET Core Identity template, which replaced
    // this file's earlier ToBaseRelativePath guard.
    var baseUri = new Uri(navigationManager.BaseUri);
    if (!Uri.TryCreate(baseUri, uri, out var redirectUri)
      || !(redirectUri.GetLeftPart(UriPartial.Path) + "/").StartsWith(baseUri.AbsoluteUri, StringComparison.Ordinal))
    {
      redirectUri = baseUri;
    }

    navigationManager.NavigateTo(redirectUri.AbsoluteUri);
  }
  // Identity framework relies on `NavigateTo` throwing in some scenarios, so we can't catch it.
  // This attribute makes it so the debugger won't break when it happens.
  [DebuggerNonUserCode]
  public void RedirectTo(string uri, Dictionary<string, object?> queryParameters)
  {
    var uriWithoutQuery = navigationManager.ToAbsoluteUri(uri).GetLeftPart(UriPartial.Path);
    var newUri = navigationManager.GetUriWithQueryParameters(uriWithoutQuery, queryParameters);
    RedirectTo(newUri);
  }
  public void RedirectToCurrentPage() => RedirectTo(CurrentPath);
  public void RedirectToCurrentPageWithStatus(string message, HttpContext context)
      => RedirectToWithStatus(CurrentPath, message, context);
  public void RedirectToInvalidUser(UserManager<AppUser> userManager, HttpContext context)
      => RedirectToWithStatus("Account/InvalidUser", $"Error: Unable to load user with ID '{userManager.GetUserId(context.User)}'.", context);
  public void RedirectToWithStatus(string uri, string message, HttpContext context)
  {
    context.Response.Cookies.Append(StatusCookieName, message, _statusCookieBuilder.Build(context));
    RedirectTo(uri);
  }
}