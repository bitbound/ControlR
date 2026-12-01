namespace ControlR.Libraries.Api.Contracts.Authz;

/// <summary>
/// Named permission presets: curated permission sets used to seed principals (the first/bootstrap
/// user, test users, and the role-to-permission backfill). These are the assignable templates that
/// Named permission presets used to seed principals (the first/bootstrap user, test users, and the
/// role-to-permission backfill). These are the canonical groupings of related permissions.
/// </summary>
public static class PermissionPresets
{
  public const string AgentInstaller = "Agent Installer";
  public const string DeviceSuperUser = "Device Superuser";
  public const string InstallerKeyManager = "Installer Key Manager";
  public const string ScriptsManager = "Scripts Manager";
  public const string SelfService = "Self Service";
  public const string ServerAdministrator = "Server Administrator";
  public const string ServiceAccountManager = "Service Account Manager";
  public const string TenantAdministrator = "Tenant Administrator";

  public static IReadOnlyDictionary<string, IReadOnlyList<string>> All { get; } = BuildPresets();

  public static IReadOnlyList<string> GetPermissions(string presetName) =>
    All.TryGetValue(presetName, out var permissions) ? permissions : [];

  private static Dictionary<string, IReadOnlyList<string>> BuildPresets()
  {
    return new Dictionary<string, IReadOnlyList<string>>
    {
      [ServerAdministrator] =
      [
        PermissionNames.ServerAuthorizationLogsRead,
        PermissionNames.ServerTenantsDelete,
        PermissionNames.ServerTenantsRead,
        PermissionNames.ServerTenantsWrite,
        PermissionNames.ServerSettingsWrite,
        PermissionNames.ServerTelemetryRead,
        PermissionNames.ServerServiceAccountsRead,
        PermissionNames.ServerServiceAccountsWrite,
        PermissionNames.ServerServiceAccountsRotateCredentials,
        PermissionNames.ServerPermissionsRead,
        PermissionNames.ServerPermissionsWrite,
        PermissionNames.TenantPermissionsRead,
        PermissionNames.TenantPermissionsDeny,
        PermissionNames.TenantAuthorizationLogsRead,
        PermissionNames.AssistSessionsConnect,
      ],

      [TenantAdministrator] =
      [
        PermissionNames.TenantSettingsRead,
        PermissionNames.TenantSettingsWrite,
        PermissionNames.TenantUsersRead,
        PermissionNames.TenantUsersWrite,
        PermissionNames.TenantUsersDelete,
        PermissionNames.TenantUserGroupsRead,
        PermissionNames.TenantUserGroupsWrite,
        PermissionNames.UserGroupAssignUsers,
        PermissionNames.TenantDeviceGroupsRead,
        PermissionNames.TenantDeviceGroupsWrite,
        PermissionNames.DeviceGroupAssignDevices,
        PermissionNames.TenantCustomersRead,
        PermissionNames.TenantCustomersWrite,
        PermissionNames.TenantTagsWrite,
        PermissionNames.TenantScriptsRead,
        PermissionNames.TenantScriptsWrite,
        PermissionNames.TenantScriptsDelete,
        PermissionNames.TenantScriptsSelfWrite,
        PermissionNames.TenantScriptsOthersRead,
        PermissionNames.TenantScriptSchedulesRead,
        PermissionNames.TenantScriptSchedulesWrite,
        PermissionNames.TenantScriptSchedulesDelete,
        PermissionNames.DeviceScriptExecute,
        PermissionNames.TenantPermissionsRead,
        PermissionNames.TenantAuthorizationLogsRead,
        PermissionNames.TenantPermissionsWrite,
        PermissionNames.TenantPermissionsDeny,
        PermissionNames.PersonalAccessTokenSelfRead,
        PermissionNames.PersonalAccessTokenSelfWrite,
        PermissionNames.PersonalAccessTokenOthersRead,
        PermissionNames.PersonalAccessTokenOthersWrite,
        PermissionNames.ServiceAccountRead,
        PermissionNames.ServiceAccountWrite,
        PermissionNames.ServiceAccountRotateCredentials,
        PermissionNames.InstallerKeySelfRead,
        PermissionNames.InstallerKeySelfWrite,
        PermissionNames.InstallerKeyOthersRead,
        PermissionNames.InstallerKeyOthersWrite,
        PermissionNames.AgentInstall,
      ],

      [DeviceSuperUser] =
      [
        PermissionNames.DeviceRead,
        PermissionNames.DeviceDelete,
        PermissionNames.DeviceAliasWrite,
        PermissionNames.DeviceTagsWrite,
        PermissionNames.DeviceDesktopPreviewRead,
        PermissionNames.DeviceOverviewRead,
        PermissionNames.DeviceLogsRead,
        PermissionNames.DeviceRemoteControlConnect,
        PermissionNames.DeviceRemoteControlInteract,
        PermissionNames.DeviceRemoteControlBlockInput,
        PermissionNames.DeviceRemoteControlElevatedDesktop,
        PermissionNames.DeviceRemoteControlPrivacyScreen,
        PermissionNames.DeviceCtrlAltDelSend,
        PermissionNames.DeviceClipboardRead,
        PermissionNames.DeviceClipboardWrite,
        PermissionNames.DeviceChatSend,
        PermissionNames.DeviceFileSystemRead,
        PermissionNames.DeviceFileSystemWrite,
        PermissionNames.DeviceFileSystemDelete,
        PermissionNames.DeviceFileSystemTransferUpload,
        PermissionNames.DeviceFileSystemTransferDownload,
        PermissionNames.DeviceTerminalUse,
        PermissionNames.DeviceScriptExecute,
        PermissionNames.DeviceVncRelayConnect,
        PermissionNames.DeviceLogonTokenCreate,
        PermissionNames.DeviceWakeSend,
        PermissionNames.DevicePowerManage,
        PermissionNames.DeviceAgentUpdate,
        PermissionNames.AssistSessionsConnect,
      ],

      // Authorship only: with no device.script.execute, a holder can write a schedule but nothing it
      // targets will run until device reach is granted separately.
      [ScriptsManager] =
      [
        PermissionNames.TenantScriptsRead,
        PermissionNames.TenantScriptsWrite,
        PermissionNames.TenantScriptsDelete,
        PermissionNames.TenantScriptsSelfWrite,
        PermissionNames.TenantScriptSchedulesRead,
        PermissionNames.TenantScriptSchedulesWrite,
        PermissionNames.TenantScriptSchedulesDelete,
      ],

      [AgentInstaller] =
      [
        PermissionNames.AgentInstall,
        PermissionNames.InstallerKeySelfRead,
        PermissionNames.InstallerKeySelfWrite,
      ],

      [InstallerKeyManager] =
      [
        PermissionNames.InstallerKeySelfRead,
        PermissionNames.InstallerKeySelfWrite,
        PermissionNames.InstallerKeyOthersRead,
        PermissionNames.InstallerKeyOthersWrite,
        PermissionNames.AgentInstall,
      ],

      [ServiceAccountManager] =
      [
        PermissionNames.ServiceAccountRead,
        PermissionNames.ServiceAccountWrite,
        PermissionNames.ServiceAccountRotateCredentials,
      ],

      // Baseline every interactive user gets: their own personal access tokens and their own script
      // library. External guest accounts are created outside UserCreator, so they receive neither.
      [SelfService] =
      [
        PermissionNames.PersonalAccessTokenSelfRead,
        PermissionNames.PersonalAccessTokenSelfWrite,
        PermissionNames.TenantScriptsSelfWrite,
      ],
    };
  }
}
