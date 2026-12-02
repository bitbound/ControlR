namespace ControlR.Libraries.Api.Contracts.Constants;

/// <summary>
/// Well-known target types for authorization change log entries.
/// </summary>
public static class AuthorizationChangeLogTargetTypes
{
  public const string AgentInstallerKey = "AgentInstallerKey";
  public const string Customer = "Customer";
  public const string DeviceGroup = "DeviceGroup";
  public const string LogonToken = "LogonToken";
  public const string PermissionAssignment = "PermissionAssignment";
  public const string PersonalAccessToken = "PersonalAccessToken";
  public const string ServiceAccount = "ServiceAccount";
  public const string ServiceAccountCredential = "ServiceAccountCredential";
  public const string User = "User";
  public const string UserGroup = "UserGroup";
}
