
namespace ControlR.Libraries.Api.Contracts.Settings;

public sealed record EffectivePreferenceDefinition<T>(
  string UserPreferenceName,
  string? TenantSettingName,
  T DefaultValue);
