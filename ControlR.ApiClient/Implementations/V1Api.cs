using ControlR.ApiClient.Interfaces.V1;

namespace ControlR.ApiClient;

internal partial class V1Api(ControlrApi client) :
  IControlrV1Api,
  IAuditLogsApi,
  ICustomersApi,
  IDeploymentOptionsApi,
  IDesktopPreviewApi,
  IDeviceFileSystemApi,
  IDeviceGroupsApi,
  IDeviceTagsApi,
  IDevicesApi,
  IDevicePwshApi,
  IEffectivePermissionsApi,
  IEffectiveUserPreferencesApi,
  IIceServersApi,
  IInstallerKeysApi,
  IInvitesApi,
  ILogonTokensApi,
  IPermissionAssignmentsApi,
  IPersonalAccessTokensApi,
  IPublicServerSettingsApi,
  IScriptFoldersApi,
  IScriptSchedulesApi,
  IScriptsApi,
  IServerAlertApi,
  IServerLogsApi,
  IServerServiceAccountsApi,
  IServerStatsApi,
  ITagsApi,
  ITenantServiceAccountsApi,
  ITenantsApi,
  ITenantSettingsApi,
  ITestEmailApi,
  IUserGroupsApi,
  IUserPreferencesApi,
  IUserServerSettingsApi,
  IUsersApi,
  IUserStorageApi,
  IVersionApi
{
  private readonly ControlrApi _client = client;

  public IAuditLogsApi AuditLogs => this;
  public ICustomersApi Customers => this;
  public IDeploymentOptionsApi DeploymentOptions => this;
  public IDesktopPreviewApi DesktopPreview => this;
  public IDeviceFileSystemApi DeviceFileSystem => this;
  public IDeviceGroupsApi DeviceGroups => this;
  public IDevicePwshApi DevicePwsh => this;
  public IDevicesApi Devices => this;
  public IDeviceTagsApi DeviceTags => this;
  public IEffectivePermissionsApi EffectivePermissions => this;
  public IEffectiveUserPreferencesApi EffectiveUserPreferences => this;
  public IIceServersApi IceServers => this;
  public IInstallerKeysApi InstallerKeys => this;
  public IInvitesApi Invites => this;
  public ILogonTokensApi LogonTokens => this;
  public IPermissionAssignmentsApi PermissionAssignments => this;
  public IPersonalAccessTokensApi PersonalAccessTokens => this;
  public IPublicServerSettingsApi PublicServerSettings => this;
  public IScriptFoldersApi ScriptFolders => this;
  public IScriptsApi Scripts => this;
  public IScriptSchedulesApi ScriptSchedules => this;
  public IServerAlertApi ServerAlert => this;
  public IServerLogsApi ServerLogs => this;
  public IServerServiceAccountsApi ServerServiceAccounts => this;
  public IServerStatsApi ServerStats => this;
  public ITagsApi Tags => this;
  public ITenantsApi Tenants => this;
  public ITenantServiceAccountsApi TenantServiceAccounts => this;
  public ITenantSettingsApi TenantSettings => this;
  public ITestEmailApi TestEmail => this;
  public IUserGroupsApi UserGroups => this;
  public IUserPreferencesApi UserPreferences => this;
  public IUsersApi Users => this;
  public IUserServerSettingsApi UserServerSettings => this;
  public IUserStorageApi UserStorage => this;
  public IVersionApi Version => this;
}