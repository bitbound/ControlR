namespace ControlR.Web.Server.Services.Users;

using System.Security.Claims;
using ControlR.Web.Server.Authn;

// The eligibility table for attaching a provider login to an existing account, kept pure so the
// security decision is testable without a sign-in round trip.
internal static class SsoAccountClaimRules
{
  public static SsoClaimDecision Decide(
    bool alreadyLinked,
    bool hasPassword,
    bool hasPendingInvite,
    bool? emailVerified)
  {
    if (alreadyLinked)
    {
      return SsoClaimDecision.RefusedLinked;
    }

    if (ProviderRefutesAddressOwnership(emailVerified))
    {
      return SsoClaimDecision.RefusedUnverifiedEmail;
    }

    return !hasPassword || hasPendingInvite
      ? SsoClaimDecision.Claim
      : SsoClaimDecision.NotClaimable;
  }

  // The provider's own address is the only address an account may be opened under. An authority that
  // asserts none vouches for nothing, so a typed address cannot stand in for it.
  public static string? GetProviderEmail(ClaimsPrincipal principal)
  {
    var email = principal.FindFirstValue(ClaimTypes.Email);
    return string.IsNullOrWhiteSpace(email) ? null : email;
  }

  // MapJsonKey writes a userinfo boolean as its string form, so the claim arrives in either casing
  // and is simply absent when the authority never sends it.
  public static bool? ParseEmailVerified(ClaimsPrincipal principal) =>
    bool.TryParse(principal.FindFirstValue(OidcAdmissionGate.EmailVerifiedClaimType), out var verified)
      ? verified
      : null;

  // One provider assertion decides both the claim path and registration, so an authority that says
  // it does not vouch for the address cannot open an account under it either.
  public static bool ProviderRefutesAddressOwnership(bool? emailVerified) => emailVerified is false;
}
