namespace ControlR.Libraries.Api.Contracts.Authz;

/// <summary>
/// Policies that constrain the sign-in session itself rather than a permission.
/// </summary>
public static class SessionPolicies
{
  public const string FullSessionClaimType = "controlr:session:full";
  public const string RequireFullSession = "RequireFullSession";
}
