using System.Diagnostics;
using ControlR.Web.Server.Authn;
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
    uri = RedirectSanitizer.StripUnsafeLeadingSlashes(uri ?? "");

    // Prevent open redirects. ToBaseRelativePath throws for anything outside the base address, so only
    // a target that is provably this app's own is handed to it. Anything else lands on the site root
    // rather than faulting the page just after someone signed in.
    if (!Uri.IsWellFormedUriString(uri, UriKind.Relative))
    {
      // The base is stripped including its trailing slash, so a target carrying extra leading slashes
      // comes back protocol-relative and would leave the site. The result needs the same collapse the
      // input got.
      uri = uri.StartsWith(navigationManager.BaseUri, StringComparison.Ordinal)
        ? RedirectSanitizer.StripUnsafeLeadingSlashes(navigationManager.ToBaseRelativePath(uri))
        : "/";
    }

    navigationManager.NavigateTo(uri);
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