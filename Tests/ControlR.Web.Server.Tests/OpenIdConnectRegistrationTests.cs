using System.Security.Claims;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Options;
using ControlR.Web.Server.Startup;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// The OIDC registration is the whole of single sign-on, and its two failure modes are silent. Register
/// nothing and the login page shows no provider; register it without the email claim or against the wrong
/// sign-in scheme and the IdP round trip succeeds before <c>Account/ExternalLogin</c> fails to find an
/// identity to build an account from.
/// </summary>
public sealed class OpenIdConnectRegistrationTests
{
  private const string ExpectedDisplayName = "Corporate SSO";

  [Fact]
  public async Task AddControlrOpenIdConnect_WithAnyOptionMissing_RegistersNoProvider()
  {
    var withoutAuthority = CreateOptions(authority: " ");
    var withoutClientId = CreateOptions(clientId: null);
    var withoutSecret = CreateOptions(clientSecret: "");

    foreach (var oidcOptions in new[] { withoutAuthority, withoutClientId, withoutSecret })
    {
      var schemes = await GetRegisteredSchemesAsync(oidcOptions);
      Assert.DoesNotContain(schemes, x => x.Name == OpenIdConnectRegistration.Scheme);
    }
  }

  [Fact]
  public async Task AddControlrOpenIdConnect_WithEveryOptionSet_RegistersTheProvider()
  {
    var schemes = await GetRegisteredSchemesAsync(CreateOptions());

    var scheme = Assert.Single(schemes, x => x.Name == OpenIdConnectRegistration.Scheme);
    Assert.Equal(ExpectedDisplayName, scheme.DisplayName);
  }

  [Fact]
  public async Task AddControlrOpenIdConnect_WithHttpAuthority_RespectsRequireHttpsMetadata()
  {
    var httpsRequired = await GetRegisteredSchemesAsync(
      CreateOptions(authority: "http://keycloak.lan/realms/controlr"));
    Assert.DoesNotContain(httpsRequired, x => x.Name == OpenIdConnectRegistration.Scheme);

    var relaxed = await GetRegisteredSchemesAsync(
      CreateOptions(authority: "http://keycloak.lan/realms/controlr", requireHttpsMetadata: false));
    Assert.Contains(relaxed, x => x.Name == OpenIdConnectRegistration.Scheme);
  }

  [Fact]
  public async Task AddControlrOpenIdConnect_WithMalformedAuthority_RegistersNoProvider()
  {
    // A scheme-less or relative authority passes a presence-only check but cannot be used to fetch
    // metadata, so the gate rejects it instead of rendering a button that fails on first click.
    var schemeless = CreateOptions(authority: "keycloak.example.com/realms/controlr");
    var relative = CreateOptions(authority: "/realms/controlr");
    // The metadata document lives at a fixed path under the authority, so a query or fragment on the
    // authority itself is carried into that request and the discovery fails.
    var withQuery = CreateOptions(authority: "https://idp.example.com/realms/controlr?tenant=1");
    var withFragment = CreateOptions(authority: "https://idp.example.com/realms/controlr#realm");
    // The handler consumes the raw option string, so a padded authority or a bare delimiter parses
    // yet still breaks metadata discovery.
    var padded = CreateOptions(authority: " https://idp.example.com/realms/controlr ");
    var bareQuery = CreateOptions(authority: "https://idp.example.com/realms/controlr?");
    var bareFragment = CreateOptions(authority: "https://idp.example.com/realms/controlr#");

    foreach (var oidcOptions in new[] { schemeless, relative, withQuery, withFragment, padded, bareQuery, bareFragment })
    {
      var schemes = await GetRegisteredSchemesAsync(oidcOptions);
      Assert.DoesNotContain(schemes, x => x.Name == OpenIdConnectRegistration.Scheme);
    }
  }

  [Fact]
  public async Task AddControlrOpenIdConnect_WithScopesMissingOpenId_RegistersNoProvider()
  {
    var schemes = await GetRegisteredSchemesAsync(CreateOptions(scopes: ["groups"]));

    Assert.DoesNotContain(schemes, x => x.Name == OpenIdConnectRegistration.Scheme);
  }

  [Fact]
  public void Configure_HandsTheExternalCookieToIdentityAndAsksTheAuthorityForEmail()
  {
    var options = ConfigureFromOptions();

    Assert.Equal("https://idp.example.com/realms/controlr", options.Authority);
    Assert.Equal("controlr-client", options.ClientId);
    Assert.Equal("s3cret", options.ClientSecret);
    // Without the Identity external scheme the ticket lands somewhere GetExternalLoginInfoAsync
    // never looks, and the callback page reports a generic external-login error.
    Assert.Equal(IdentityConstants.ExternalScheme, options.SignInScheme);
    Assert.Equal("code", options.ResponseType);
    Assert.True(options.UsePkce);
    Assert.True(options.RequireHttpsMetadata);
    // Identity reads the principal from the external cookie, not saved tokens, so persisting them
    // only leaks IdP tokens into the browser and risks blowing the header size budget.
    Assert.False(options.SaveTokens);
    Assert.True(options.GetClaimsFromUserInfoEndpoint);
    Assert.Contains("openid", options.Scope);
    Assert.Contains("email", options.Scope);

    var relaxed = ConfigureFromOptions(CreateOptions(requireHttpsMetadata: false));
    Assert.False(relaxed.RequireHttpsMetadata);
  }

  [Fact]
  public async Task Configure_WithTokenResponse_KeepsOnlyTheIdTokenForSignOut()
  {
    // Sign-out needs the id_token to prove which provider session to end, and nothing else. Saving
    // every returned token would put the access and refresh tokens in the browser too.
    var options = ConfigureFromOptions();
    var properties = new AuthenticationProperties();
    var context = new TokenResponseReceivedContext(
      new DefaultHttpContext(),
      new AuthenticationScheme(OpenIdConnectRegistration.Scheme, null, typeof(OpenIdConnectHandler)),
      options,
      new ClaimsPrincipal(new ClaimsIdentity("oidc")),
      properties)
    {
      ProtocolMessage = new OpenIdConnectMessage(),
      TokenEndpointResponse = new OpenIdConnectMessage
      {
        IdToken = "id-token-value",
        AccessToken = "access-token-value",
        RefreshToken = "refresh-token-value",
      },
    };

    await options.Events.TokenResponseReceived(context);

    Assert.Multiple(
      () => Assert.Equal("id-token-value", properties.GetTokenValue(OidcSignOutService.IdTokenName)),
      () => Assert.Null(properties.GetTokenValue("access_token")),
      () => Assert.Null(properties.GetTokenValue("refresh_token")),
      () => Assert.False(options.SaveTokens));
  }

  [Fact]
  public void Configure_WithBlankAndPaddedScopes_FiltersAndFallsBack()
  {
    // The list is taken as-is from the operator, so blank entries never reach the wire and a
    // list of only blank entries gets the documented default rather than an empty scope set.
    var blank = ConfigureFromOptions(CreateOptions(scopes: ["", "  "]));
    Assert.Equal(["openid", "profile", "email"], blank.Scope);

    var padded = ConfigureFromOptions(CreateOptions(scopes: [" openid ", "", " email "]));
    Assert.Equal(["openid", "email"], padded.Scope);
  }

  [Fact]
  public async Task Configure_WithBlankGroupsClaim_FallsBackToGroups()
  {
    // An operator who uncomments the compose example and leaves it empty must get the default
    // claim mapped and matched, rather than an empty claim name that matches nothing.
    var options = ConfigureFromOptions(CreateOptions(groupsClaim: ""));
    var identity = BuildIdentityFromUserInfo(options, "{\"groups\": [\"operators\"]}");
    Assert.Contains(identity.Claims, claim => claim.Type == "groups" && claim.Value == "operators");

    var context = await RunTicketReceivedAsync(
      CreateOptions(requiredGroups: ["operators"], groupsClaim: ""),
      PrincipalWithClaim("groups", "operators"));

    Assert.Null(context.Result);
    Assert.Equal(0, context.HttpContext.Response.Headers.Location.Count);
  }

  [Fact]
  public async Task Configure_WithClaimNamesForOtherClaim_ReportsOrdinaryRefusal()
  {
    var context = await RunTicketReceivedAsync(
      CreateOptions(requiredGroups: ["controlr-users"]),
      PrincipalWithClaim("_claim_names", "email"));

    var location = Uri.UnescapeDataString(context.HttpContext.Response.Headers.Location.ToString());
    Assert.DoesNotContain(OidcAdmissionGate.AdmissionOverageMessage, location, StringComparison.Ordinal);
    Assert.Contains(OidcAdmissionGate.AdmissionRefusedMessage, location, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Configure_WithClaimNamesForThatClaim_ReportsOverage()
  {
    // Entra's code flow reports the same overage as an entry in _claim_names for the configured
    // claim, so the marker is read for whatever the operator points the gate at.
    foreach (var groupsClaim in new[] { "groups", "roles" })
    {
      var context = await RunTicketReceivedAsync(
        CreateOptions(requiredGroups: ["operators"], groupsClaim: groupsClaim),
        PrincipalWithClaim("_claim_names", groupsClaim));

      var location = Uri.UnescapeDataString(context.HttpContext.Response.Headers.Location.ToString());
      Assert.Contains(OidcAdmissionGate.AdmissionOverageMessage, location, StringComparison.Ordinal);
    }
  }

  [Fact]
  public async Task Configure_WithCustomGroupsClaim_AdmitsIdentityCarryingThatClaim()
  {
    var context = await RunTicketReceivedAsync(
      CreateOptions(requiredGroups: ["operators"], groupsClaim: "roles"),
      PrincipalWithClaim("roles", "operators"));

    Assert.Null(context.Result);
    Assert.Equal(0, context.HttpContext.Response.Headers.Location.Count);
  }

  [Fact]
  public async Task Configure_WithCustomGroupsClaim_AdmitsIdentityCarryingTheRoleUri()
  {
    // The handler maps the roles claim to the Role URI, so the gate must match that URI too.
    var context = await RunTicketReceivedAsync(
      CreateOptions(requiredGroups: ["operators"], groupsClaim: "roles"),
      PrincipalWithClaim(ClaimTypes.Role, "operators"));

    Assert.Null(context.Result);
    Assert.Equal(0, context.HttpContext.Response.Headers.Location.Count);
  }

  [Fact]
  public void Configure_WithCustomGroupsClaim_MapsThatNameFromUserinfo()
  {
    // The userinfo document is read only through the mapped actions, so an unmapped name would leave
    // the admission check blind even when the authority answers with it. Drive the same
    // ClaimAction.Run call the handler makes rather than reading the action's label.
    var options = ConfigureFromOptions(CreateOptions(groupsClaim: "roles"));
    var identity = BuildIdentityFromUserInfo(options, "{\"roles\": [\"operators\"]}");
    Assert.Contains(identity.Claims, claim => claim.Type == "roles" && claim.Value == "operators");
  }

  [Fact]
  public async Task Configure_WithCustomGroupsClaim_RefusesIdentityCarryingOnlyGroups()
  {
    // The configured name replaces groups rather than adding to it, so an identity whose membership
    // lives only under the default name is not admitted by a check pointed somewhere else.
    var context = await RunTicketReceivedAsync(
      CreateOptions(requiredGroups: ["operators"], groupsClaim: "roles"),
      PrincipalWithClaim("groups", "operators"));

    Assert.NotNull(context.Result);
    Assert.True(context.Result.Handled);
  }

  [Fact]
  public void Configure_WithEmailVerifiedInUserInfo_MapsTheClaim()
  {
    // The account claim path refuses an address the authority does not vouch for, so the boolean has
    // to survive the userinfo read rather than be dropped as unmapped.
    var options = ConfigureFromOptions();

    var refused = BuildIdentityFromUserInfo(options, "{\"email\": \"tech@corp.local\", \"email_verified\": false}");
    var refusedClaim = Assert.Single(refused.Claims, claim => claim.Type == "email_verified");
    Assert.True(bool.TryParse(refusedClaim.Value, out var refusedValue));
    Assert.False(refusedValue);

    var vouched = BuildIdentityFromUserInfo(options, "{\"email\": \"tech@corp.local\", \"email_verified\": true}");
    var vouchedClaim = Assert.Single(vouched.Claims, claim => claim.Type == "email_verified");
    Assert.True(bool.TryParse(vouchedClaim.Value, out var vouchedValue));
    Assert.True(vouchedValue);

    // An authority that never sends the claim must leave it absent, which the claim path reads as
    // not refuted rather than as a refusal.
    var silent = BuildIdentityFromUserInfo(options, "{\"email\": \"tech@corp.local\"}");
    Assert.DoesNotContain(silent.Claims, claim => claim.Type == "email_verified");
  }

  [Fact]
  public async Task Configure_WithHasgroupsInUserinfo_ReportsOverage()
  {
    // The userinfo document is read only through the mapped actions, so the mapping is pinned
    // through the same ClaimActions the handler invokes.
    var oidcOptions = CreateOptions(requiredGroups: ["controlr-users"]);
    var options = ConfigureFromOptions(oidcOptions);
    var identity = BuildIdentityFromUserInfo(options, "{\"hasgroups\": true}");

    var context = await RunTicketReceivedAsync(oidcOptions, new ClaimsPrincipal(identity));

    var location = Uri.UnescapeDataString(context.HttpContext.Response.Headers.Location.ToString());
    Assert.Contains(OidcAdmissionGate.AdmissionOverageMessage, location, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Configure_WithNonDefaultClaim_IgnoresHasgroupsOverage()
  {
    // Entra's hasgroups marker is the signal for the groups claim only, so a check pointed at a
    // different claim must not turn an ordinary refusal into the overage explanation.
    var context = await RunTicketReceivedAsync(
      CreateOptions(requiredGroups: ["operators"], groupsClaim: "roles"),
      PrincipalWithClaim(OidcAdmissionGate.GroupOverageClaimType, "true"));

    var location = Uri.UnescapeDataString(context.HttpContext.Response.Headers.Location.ToString());
    Assert.DoesNotContain(OidcAdmissionGate.AdmissionOverageMessage, location, StringComparison.Ordinal);
    Assert.Contains(OidcAdmissionGate.AdmissionRefusedMessage, location, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Configure_WithNoRequiredGroups_AdmitsIdentityWithoutGroups()
  {
    var context = await RunTicketReceivedAsync(CreateOptions(), PrincipalWithGroups());

    Assert.Null(context.Result);
    Assert.Equal(0, context.HttpContext.Response.Headers.Location.Count);
  }

  [Fact]
  public async Task Configure_WithRequiredGroups_AdmitsIdentityInGroup()
  {
    var context = await RunTicketReceivedAsync(
      CreateOptions(requiredGroups: ["controlr-users"]),
      PrincipalWithGroups("controlr-users"));

    Assert.Null(context.Result);
    Assert.Equal(0, context.HttpContext.Response.Headers.Location.Count);
  }

  [Fact]
  public async Task Configure_WithRequiredGroups_AdmitsWhenAnyGroupMatches()
  {
    var context = await RunTicketReceivedAsync(
      CreateOptions(requiredGroups: ["controlr-users", "controlr-admins"]),
      PrincipalWithGroups("other-team", "controlr-admins"));

    Assert.Null(context.Result);
    Assert.Equal(0, context.HttpContext.Response.Headers.Location.Count);
  }

  [Fact]
  public async Task Configure_WithRequiredGroups_RefusesIdentityOutsideGroup()
  {
    var context = await RunTicketReceivedAsync(
      CreateOptions(requiredGroups: ["controlr-users"]),
      PrincipalWithGroups("other-team"));

    Assert.NotNull(context.Result);
    Assert.True(context.Result.Handled);
    var location = context.HttpContext.Response.Headers.Location.ToString();
    Assert.StartsWith("/Account/ExternalLogin", location, StringComparison.Ordinal);
    Assert.Contains("RemoteError", location, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Configure_WithRequiredGroups_RefusesIdentityWithNoGroups()
  {
    var context = await RunTicketReceivedAsync(
      CreateOptions(requiredGroups: ["controlr-users"]),
      PrincipalWithGroups());

    Assert.NotNull(context.Result);
    Assert.True(context.Result.Handled);
    Assert.Contains("RemoteError", context.HttpContext.Response.Headers.Location.ToString(), StringComparison.Ordinal);
  }

  [Fact]
  public async Task Configure_WithRequiredGroups_ReportsOverageWhenTheAuthorityOmitsTheClaim()
  {
    // An authority that will not inline the membership list cannot be checked, and telling the
    // operator so is the only way they can tell that apart from an unauthorized account.
    var context = await RunTicketReceivedAsync(
      CreateOptions(requiredGroups: ["controlr-users"]),
      PrincipalWithOverage());

    var location = Uri.UnescapeDataString(context.HttpContext.Response.Headers.Location.ToString());
    Assert.Contains(OidcAdmissionGate.AdmissionOverageMessage, location, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Configure_WithRequiredGroups_StillRefusesOrdinarilyWhenOverageIsAbsent()
  {
    var context = await RunTicketReceivedAsync(
      CreateOptions(requiredGroups: ["controlr-users"]),
      PrincipalWithGroups("other-team"));

    var location = Uri.UnescapeDataString(context.HttpContext.Response.Headers.Location.ToString());
    Assert.DoesNotContain(OidcAdmissionGate.AdmissionOverageMessage, location, StringComparison.Ordinal);
    Assert.Contains(OidcAdmissionGate.AdmissionRefusedMessage, location, StringComparison.Ordinal);
  }

  [Fact]
  public void Configure_WithScopes_SendsExactlyTheConfiguredScopes()
  {
    // The operator requests the scopes; the server never infers a membership scope, because an
    // authority that rejects an unknown scope must not break every SSO sign-in.
    var armed = ConfigureFromOptions(CreateOptions(
      requiredGroups: ["controlr-users"],
      groupsClaim: "roles",
      scopes: ["openid", "profile", "email", "groups"]));
    Assert.Equal(["openid", "profile", "email", "groups"], armed.Scope);

    // The default list keeps the sign-up-form email scope and nothing more, because the server
    // cannot know what an authority wants for membership.
    var defaults = ConfigureFromOptions(CreateOptions(requiredGroups: ["controlr-users"]));
    Assert.Equal(["openid", "profile", "email"], defaults.Scope);
  }

  [Fact]
  public async Task Configure_WithWhitespacePaddedGroupsClaim_AdmitsIdentityCarryingThatClaim()
  {
    // The gate trims the configured name, so an operator who left surrounding spaces around the
    // value is not refused for the real claim.
    var context = await RunTicketReceivedAsync(
      CreateOptions(requiredGroups: ["operators"], groupsClaim: " roles "),
      PrincipalWithClaim("roles", "operators"));

    Assert.Null(context.Result);
    Assert.Equal(0, context.HttpContext.Response.Headers.Location.Count);
  }

  // The handler reads the userinfo document only through the mapped actions, so the fixture goes
  // through the same call rather than reading claims out of the options object.
  private static ClaimsIdentity BuildIdentityFromUserInfo(OpenIdConnectOptions options, string userInfoJson)
  {
    var identity = new ClaimsIdentity("oidc");
    using var document = System.Text.Json.JsonDocument.Parse(userInfoJson);
    foreach (var action in options.ClaimActions)
    {
      action.Run(document.RootElement, identity, "https://idp.example.com/realms/controlr");
    }
    return identity;
  }

  private static OpenIdConnectOptions ConfigureFromOptions(OidcOptions? oidcOptions = null)
  {
    var options = new OpenIdConnectOptions();
    OpenIdConnectRegistration.Configure(options, oidcOptions ?? CreateOptions());
    return options;
  }

  private static OidcOptions CreateOptions(
    string? authority = "https://idp.example.com/realms/controlr",
    string? clientId = "controlr-client",
    string? clientSecret = "s3cret",
    bool requireHttpsMetadata = true,
    string[]? requiredGroups = null,
    string? groupsClaim = null,
    string[]? scopes = null) =>
    new()
    {
      Authority = authority,
      ClientId = clientId,
      ClientSecret = clientSecret,
      DisplayName = ExpectedDisplayName,
      RequireHttpsMetadata = requireHttpsMetadata,
      RequiredGroups = requiredGroups ?? [],
      GroupsClaim = groupsClaim ?? OidcOptions.DefaultGroupsClaim,
      Scopes = scopes ?? OidcOptions.DefaultScopes,
    };

  private static async Task<IReadOnlyList<AuthenticationScheme>> GetRegisteredSchemesAsync(OidcOptions oidcOptions)
  {
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddAuthentication().AddControlrOpenIdConnect(oidcOptions);

    var provider = services.BuildServiceProvider();
    return (await provider.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync()).ToList();
  }

  private static ClaimsPrincipal PrincipalWithClaim(string claimType, params string[] values)
  {
    var claims = values.Select(value => new Claim(claimType, value)).ToList();
    claims.Add(new Claim(ClaimTypes.NameIdentifier, "subject-123"));
    return new ClaimsPrincipal(new ClaimsIdentity(claims, "oidc"));
  }

  private static ClaimsPrincipal PrincipalWithGroups(params string[] groups) =>
    PrincipalWithClaim(OidcOptions.DefaultGroupsClaim, groups);

  // The shape an authority uses when the membership list is too long to inline.
  private static ClaimsPrincipal PrincipalWithOverage() =>
    PrincipalWithClaim(OidcAdmissionGate.GroupOverageClaimType, "true");

  private static async Task<TicketReceivedContext> RunTicketReceivedAsync(OidcOptions oidcOptions, ClaimsPrincipal principal)
  {
    var options = ConfigureFromOptions(oidcOptions);
    var scheme = new AuthenticationScheme(OpenIdConnectRegistration.Scheme, null, typeof(OpenIdConnectHandler));
    var ticket = new AuthenticationTicket(principal, new AuthenticationProperties(), OpenIdConnectRegistration.Scheme);
    var context = new TicketReceivedContext(new DefaultHttpContext(), scheme, options, ticket)
    {
      ReturnUri = "/Account/ExternalLogin?ReturnUrl=%2F&Action=LoginCallback",
    };

    await options.Events.TicketReceived(context);
    return context;
  }
}
