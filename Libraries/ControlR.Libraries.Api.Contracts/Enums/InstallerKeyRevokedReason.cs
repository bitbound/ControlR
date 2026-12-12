using System.Text.Json.Serialization;

namespace ControlR.Libraries.Api.Contracts.Enums;

/// <summary>
/// Why an <c>AgentInstallerKey</c> was revoked. <see cref="Compromised"/> commands an uninstall of
/// the key's agents regardless of the key's revoke policy.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InstallerKeyRevokedReason
{
  Retired = 0,
  Compromised = 1,
  Other = 2
}
