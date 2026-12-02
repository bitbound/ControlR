using ControlR.Web.Server.Primitives;

namespace ControlR.Web.Server.Services.AgentInstaller;

/// <summary>
/// A create request names the kind of key it wants, but a key is its limits and the stored type is
/// computed from them, so a declaration its own limits contradict is refused rather than quietly
/// saved as the different key the limits describe.
/// </summary>
public static class InstallerKeyCreatePolicy
{
  public static HttpResult ValidateLimits(InstallerKeyType declaredType, uint? allowedUses, DateTimeOffset? expiration) =>
    declaredType switch
    {
      InstallerKeyType.TimeBased when expiration is null =>
        HttpResult.Fail(HttpResultErrorCode.ValidationFailed, "A time-based key requires an expiration"),
      InstallerKeyType.Persistent when allowedUses is not null || expiration is not null =>
        HttpResult.Fail(HttpResultErrorCode.ValidationFailed, "A persistent key cannot carry a use limit or an expiration"),
      _ => HttpResult.Ok(),
    };
}
