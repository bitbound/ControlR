using System.Text.Json;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Components.Account.Pages;
using ControlR.Web.Server.Components.Account.Pages.Manage;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;

namespace ControlR.Web.Server.Components.Account;

internal static class IdentityComponentsEndpointRouteBuilderExtensions
{
  // These endpoints are required by the Identity Razor components defined in the /Components/Account/Pages directory of this project.
  public static IEndpointConventionBuilder MapAdditionalIdentityEndpoints(this IEndpointRouteBuilder endpoints)
  {
    ArgumentNullException.ThrowIfNull(endpoints);

    var accountGroup = endpoints.MapGroup("/Account");

    accountGroup.MapPost("/PerformExternalLogin", (
        HttpContext context,
        [FromServices] SignInManager<AppUser> signInManager,
        [FromForm] string provider,
        [FromForm] string returnUrl) =>
    {
      IEnumerable<KeyValuePair<string, StringValues>> query = [
               new("ReturnUrl", returnUrl),
                 new("Action", ExternalLogin.LoginCallbackAction)];

      var redirectUrl = UriHelper.BuildRelative(
               context.Request.PathBase,
               "/Account/ExternalLogin",
               QueryString.Create(query));

      var properties = signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl);
      return TypedResults.Challenge(properties, [provider]);
    });

    accountGroup.MapPost("/Logout", async (
        HttpContext context,
        [FromServices] SignInManager<AppUser> signInManager,
        [FromServices] IOidcSignOutService oidcSignOut,
        [FromForm] string returnUrl) =>
    {
      // Read the provider token before the sign-out clears the session that carries it.
      var idToken = (await context.AuthenticateAsync(IdentityConstants.ApplicationScheme))
        .Properties?.GetTokenValue(OidcSignOutService.IdTokenName);

      await signInManager.SignOutAsync();

      // The provider session outlives the ControlR cookie, so the next person at this browser would
      // walk back in as the previous user. Leave for the authority and let it end that session too.
      var endSessionUrl = await oidcSignOut.TryGetEndSessionUrlAsync(idToken, context.RequestAborted);
      if (endSessionUrl is not null)
      {
        return TypedResults.Redirect(endSessionUrl);
      }

      // LocalRedirect throws on a non-local target, and returnUrl is attacker-controlled form data,
      // so the template's bare form would turn a poisoned post into a 500 after sign-out already
      // committed. Anything not local falls back to the app root instead.
      var target = $"~/{returnUrl}";
      return TypedResults.LocalRedirect(RedirectHttpResult.IsLocalUrl(target) ? target : "~/");
    });

    accountGroup.MapPost("/PasskeyCreationOptions", async (
        HttpContext context,
        [FromServices] UserManager<AppUser> userManager,
        [FromServices] SignInManager<AppUser> signInManager,
        [FromServices] IAntiforgery antiforgery,
        [FromServices] IOptionsMonitor<AppOptions> appOptions) =>
    {
      if (appOptions.CurrentValue.DisableLocalAuth)
      {
        return Results.NotFound();
      }

      // Checked inside the handler, not with RequireAuthorization, so the DisableLocalAuth check
      // above still answers 404 before any authentication challenge can redirect.
      if (context.User.HasClaim(claim => claim.Type == PrincipalClaimTypes.CredentialId))
      {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
      }

      await antiforgery.ValidateRequestAsync(context);

      var user = await userManager.GetUserAsync(context.User);
      if (user is null)
      {
        return Results.NotFound($"Unable to load user with ID '{userManager.GetUserId(context.User)}'.");
      }

      var userId = await userManager.GetUserIdAsync(user);
      var userName = await userManager.GetUserNameAsync(user) ?? "User";
      var optionsJson = await signInManager.MakePasskeyCreationOptionsAsync(new()
      {
        Id = userId,
        Name = userName,
        DisplayName = userName
      });
      return TypedResults.Content(optionsJson, contentType: "application/json");
    });

    accountGroup.MapPost("/PasskeyRequestOptions", async (
        HttpContext context,
        [FromServices] UserManager<AppUser> userManager,
        [FromServices] SignInManager<AppUser> signInManager,
        [FromServices] IAntiforgery antiforgery,
        [FromServices] IOptionsMonitor<AppOptions> appOptions,
        [FromQuery] string? username) =>
    {
      if (appOptions.CurrentValue.DisableLocalAuth)
      {
        return Results.NotFound();
      }

      await antiforgery.ValidateRequestAsync(context);

      var user = string.IsNullOrEmpty(username) ? null : await userManager.FindByNameAsync(username);
      var optionsJson = await signInManager.MakePasskeyRequestOptionsAsync(user);
      return TypedResults.Content(optionsJson, contentType: "application/json");
    });

    var manageGroup = accountGroup
      .MapGroup("/Manage")
      .RequireAuthorization(SessionPolicies.RequireFullSession);

    manageGroup.MapPost("/LinkExternalLogin", async (
        HttpContext context,
        [FromServices] SignInManager<AppUser> signInManager,
        [FromForm] string provider) =>
    {
      // Clear the existing external cookie to ensure a clean login process
      await context.SignOutAsync(IdentityConstants.ExternalScheme);

      var redirectUrl = UriHelper.BuildRelative(
               context.Request.PathBase,
               "/Account/Manage/ExternalLogins",
               QueryString.Create("Action", ExternalLogins.LinkLoginCallbackAction));

      var properties = signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl, signInManager.UserManager.GetUserId(context.User));
      return TypedResults.Challenge(properties, [provider]);
    });

    var loggerFactory = endpoints.ServiceProvider.GetRequiredService<ILoggerFactory>();
    var downloadLogger = loggerFactory.CreateLogger("DownloadPersonalData");

    manageGroup.MapPost("/DownloadPersonalData", async (
        HttpContext context,
        [FromServices] UserManager<AppUser> userManager,
        [FromServices] AuthenticationStateProvider authenticationStateProvider) =>
    {
      var user = await userManager.GetUserAsync(context.User);
      if (user is null)
      {
        return Results.NotFound($"Unable to load user with ID '{userManager.GetUserId(context.User)}'.");
      }

      var userId = await userManager.GetUserIdAsync(user);
      downloadLogger.LogInformation("User with ID '{UserId}' asked for their personal data.", userId);

      // Values are nullable because the authenticator key is absent for users who never enabled
      // two-factor authentication.
      var personalData = new Dictionary<string, string?>();
      var personalDataProps = typeof(AppUser).GetProperties().Where(
               prop => Attribute.IsDefined(prop, typeof(PersonalDataAttribute)));
      foreach (var p in personalDataProps)
      {
        personalData.Add(p.Name, p.GetValue(user)?.ToString() ?? "null");
      }

      var logins = await userManager.GetLoginsAsync(user);
      foreach (var l in logins)
      {
        personalData.Add($"{l.LoginProvider} external login provider key", l.ProviderKey);
      }

      personalData.Add("Authenticator Key", await userManager.GetAuthenticatorKeyAsync(user));
      var fileBytes = JsonSerializer.SerializeToUtf8Bytes(personalData);

      context.Response.Headers.TryAdd("Content-Disposition", "attachment; filename=PersonalData.json");
      return TypedResults.File(fileBytes, contentType: "application/json", fileDownloadName: "PersonalData.json");
    });

    return accountGroup;
  }
}