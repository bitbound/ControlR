namespace ControlR.Web.Server.Services.Users;

internal enum SsoClaimDecision
{
  RefusedLinked,
  RefusedUnverifiedEmail,
  NotClaimable,
  Claim,
}
