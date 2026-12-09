namespace ControlR.Web.Server.Services.Users;

internal enum SsoClaimDecision
{
  RefusedLinked,
  RefusedUnverifiedEmail,
  NotClaimable,
  Claim,
}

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

    if (emailVerified is false)
    {
      return SsoClaimDecision.RefusedUnverifiedEmail;
    }

    return !hasPassword || hasPendingInvite
      ? SsoClaimDecision.Claim
      : SsoClaimDecision.NotClaimable;
  }
}
