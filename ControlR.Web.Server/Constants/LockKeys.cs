namespace ControlR.Web.Server.Constants;

/// <summary>
/// Keys for <see cref="ControlR.Libraries.Shared.Services.Locks.IAsyncLock"/>. Each prefix names the
/// operation being serialized, so two subsystems locking on the same id do not block each other.
/// </summary>
public static class LockKeys
{
  public static string GetInstallerKey(Guid keyId) => $"installer-key:{keyId}";

  public static string GetPermissionPrincipalReplace(
    PermissionPrincipalKind principalKind,
    Guid principalId) => $"permission-replace:{principalKind}:{principalId}";

  public static string GetScriptCatchUpDevice(Guid deviceId) => $"script-catchup:{deviceId}";
}
