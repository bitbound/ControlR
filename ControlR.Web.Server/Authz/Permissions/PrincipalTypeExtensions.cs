namespace ControlR.Web.Server.Authz.Permissions;

public static class PrincipalTypeExtensions
{
  /// <summary>
  /// Maps a <see cref="PrincipalType"/> to the <see cref="AuditLogActorTypes"/>
  /// value used for audit attribution. Unmapped types (e.g. <see cref="PrincipalType.UserGroup"/>)
  /// fall back to <see cref="AuditLogActorTypes.System"/>.
  /// </summary>
  public static string ToAuditLogActorType(this PrincipalType principalType) => principalType switch
  {
    PrincipalType.User => AuditLogActorTypes.User,
    PrincipalType.ServerServiceAccount or PrincipalType.TenantServiceAccount => AuditLogActorTypes.ServiceAccount,
    _ => AuditLogActorTypes.System
  };
}
