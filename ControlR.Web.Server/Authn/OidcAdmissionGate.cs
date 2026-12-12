using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;

namespace ControlR.Web.Server.Authn;

/// <summary>
/// Decides whether the provider vouches for an identity and turns a refusal into a login-page error.
/// </summary>
internal static class OidcAdmissionGate
{
  internal const string AdmissionOverageMessage =
    "This server restricts sign-in by group membership, but the identity provider reported that this account "
    + "belongs to more groups than it can list in a token. Ask your administrator to assign a smaller set of groups.";

  internal const string AdmissionRefusedMessage =
    "This account is not a member of any group authorized to sign in to this server. Contact your administrator.";

  // Entra's code flow reports the same overage as a list of claim names, one entry per name, so the
  // configured claim appears there when the authority refuses to inline the membership list.
  internal const string ClaimNamesClaimType = "_claim_names";

  // Mapped from userinfo alongside the email claim. Present-and-false means the authority does not
  // vouch for the address, which matters to the account claim path.
  internal const string EmailVerifiedClaimType = "email_verified";

  // An authority that will not inline the membership list signals that instead, so an empty claim set
  // here means the check could not be made rather than that the account is unauthorized.
  internal const string GroupOverageClaimType = "hasgroups";

  // TicketReceived is the last event before the external cookie is written, and by then the
  // principal carries both the id_token claims and the userinfo claims. Refusing here covers
  // sign-in, registration and account linking with one gate, because all three challenge this
  // same scheme, and it leaves no cookie behind for a later page to consume.
  internal static Task HandleTicketReceived(TicketReceivedContext context, OidcOptions oidcOptions)
  {
    if (IsAdmitted(context.Principal, oidcOptions))
    {
      return Task.CompletedTask;
    }

    context.HandleResponse();
    var groupsClaim = OidcConfigurationRules.ResolveGroupsClaim(oidcOptions);
    var message = HasGroupOverage(context.Principal, groupsClaim) ? AdmissionOverageMessage : AdmissionRefusedMessage;
    var query = QueryString.Create("RemoteError", message);
    context.Response.Redirect(UriHelper.BuildRelative(
      context.Request.PathBase, "/Account/ExternalLogin", query));
    return Task.CompletedTask;
  }

  internal static bool IsAdmitted(ClaimsPrincipal? principal, OidcOptions oidcOptions)
  {
    if (oidcOptions.RequiredGroups.Length == 0)
    {
      return true;
    }

    if (principal is null)
    {
      return false;
    }

    var groupsClaim = OidcConfigurationRules.ResolveGroupsClaim(oidcOptions);
    foreach (var claimType in CandidateClaimTypes(groupsClaim))
    {
      if (principal.FindAll(claimType).Any(claim => oidcOptions.RequiredGroups.Contains(claim.Value)))
      {
        return true;
      }
    }

    return false;
  }

  // The handler applies the inbound claim type map when it builds the identity, so a short claim
  // name can reach the principal under its long URI instead of the name the authority used. Both the
  // configured name and its mapped value are consulted rather than only the configured name.
  private static IEnumerable<string> CandidateClaimTypes(string groupsClaim)
  {
    yield return groupsClaim;

    if (JsonWebTokenHandler.DefaultInboundClaimTypeMap.TryGetValue(groupsClaim, out var mapped) &&
      !string.Equals(mapped, groupsClaim, StringComparison.Ordinal))
    {
      yield return mapped;
    }
  }

  // The hasgroups marker is Entra's signal for the groups claim only, so it is read only when the
  // resolved claim is the default groups claim. The _claim_names marker is read for whatever the
  // operator configured.
  private static bool HasGroupOverage(ClaimsPrincipal? principal, string groupsClaim)
  {
    if (principal is null)
    {
      return false;
    }

    if (string.Equals(groupsClaim, OidcOptions.DefaultGroupsClaim, StringComparison.OrdinalIgnoreCase) &&
      principal.FindFirst(GroupOverageClaimType) is not null)
    {
      return true;
    }

    return principal.FindAll(ClaimNamesClaimType)
      .Any(claim => string.Equals(claim.Value?.Trim(), groupsClaim, StringComparison.OrdinalIgnoreCase));
  }
}