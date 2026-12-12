using ControlR.Libraries.Api.Contracts.Constants;

namespace ControlR.Libraries.Api.Contracts.Settings;

public static class EffectivePreferenceDefinitions
{
  public static EffectivePreferenceDefinition<bool> NotifyUserOnSessionStart { get; } =
    new(
      UserPreferenceNames.NotifyUserOnSessionStart,
      TenantSettingNames.NotifyUserOnSessionStart,
      true);
}
