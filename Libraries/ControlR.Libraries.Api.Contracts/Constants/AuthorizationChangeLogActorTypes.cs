namespace ControlR.Libraries.Api.Contracts.Constants;

/// <summary>
/// Well-known actor principal types for authorization change log entries.
/// Mirrors the canonical principal-type claim values.
/// </summary>
public static class AuthorizationChangeLogActorTypes
{
  public const string ServiceAccount = "service-account";
  public const string System = "system";
  public const string User = "user";
}
