namespace ControlR.Libraries.Api.Contracts.Constants;

/// <summary>
/// Well-known target types for audit log entries.
/// </summary>
public static class AuditLogTargetTypes
{
  public const string AgentInstallerKey = "AgentInstallerKey";
  public const string Customer = "Customer";
  public const string DeviceGroup = "DeviceGroup";
  public const string LogonToken = "LogonToken";
  public const string PermissionAssignment = "PermissionAssignment";
  public const string PersonalAccessToken = "PersonalAccessToken";
  public const string ScriptDefinition = "ScriptDefinition";
  public const string ScriptSchedule = "ScriptSchedule";
  public const string ServiceAccount = "ServiceAccount";
  public const string ServiceAccountCredential = "ServiceAccountCredential";
  public const string User = "User";
  public const string UserGroup = "UserGroup";
}
