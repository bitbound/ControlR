namespace ControlR.Web.Server.Authz.Policies;

/// <summary>
/// Policies that constrain the sign-in session itself rather than a permission.
/// </summary>
public static class SessionPolicies
{
  public const string RequireFullSession = "RequireFullSession";
}
