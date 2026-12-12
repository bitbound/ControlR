using System.Collections.Immutable;

namespace ControlR.Web.Server.Authz.Permissions;

/// <summary>
/// The permissions that belong to each experimental feature. A disabled flag hides its permissions
/// from the client policy projection, from server-rendered UI gates, and from the assignable
/// catalog. It does not delete grants or block the API, so a grant made while a feature is hidden
/// takes effect once the flag is enabled.
/// </summary>
public static class ExperimentalPermissions
{
  private static readonly ImmutableArray<string> _flashAssist = ImmutableArray.Create(
    PermissionNames.AssistSessionsConnect);

  private static readonly ImmutableArray<string> _scripting = ImmutableArray.Create(
    PermissionNames.TenantScriptsRead,
    PermissionNames.TenantScriptsWrite,
    PermissionNames.TenantScriptsDelete,
    PermissionNames.TenantScriptsSelfWrite,
    PermissionNames.TenantScriptsOthersRead,
    PermissionNames.TenantScriptSchedulesRead,
    PermissionNames.TenantScriptSchedulesWrite,
    PermissionNames.TenantScriptSchedulesDelete,
    PermissionNames.DeviceScriptExecute);

  /// <summary>
  /// The permissions hidden because their feature's flag is off. Empty when every flag is on.
  /// </summary>
  public static IReadOnlySet<string> GetHiddenPermissions(ExperimentalFeatures features)
  {
    var hidden = new HashSet<string>(StringComparer.Ordinal);
    if (!features.EnableScripting)
    {
      hidden.UnionWith(_scripting);
    }

    if (!features.EnableFlashAssist)
    {
      hidden.UnionWith(_flashAssist);
    }

    return hidden;
  }
}