namespace ControlR.Web.Server.Constants;

/// <summary>
/// Keys for the keyed locks in <see cref="ControlR.Libraries.Shared.Services.Locks.IAsyncLock"/>. Each
/// prefix names the operation being serialized rather than only the entity, because two subsystems that
/// both lock on a device or a key id must not block each other by accident.
/// </summary>
public static class LockKeys
{
  public static string GetInstallerKey(Guid keyId) => $"installer-key:{keyId}";

  public static string GetPermissionPrincipalReplace(
    PermissionPrincipalKind principalKind,
    Guid principalId) => $"permission-replace:{principalKind}:{principalId}";

  public static string GetScriptCatchUpDevice(Guid deviceId) => $"script-catchup:{deviceId}";
}
