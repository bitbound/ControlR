using System.Text.Json.Serialization;

namespace ControlR.Libraries.Api.Contracts.Enums;

/// <summary>
/// What an installer key can still do, computed by the server when it lists keys. A revoked key
/// reports <see cref="AutoUninstalls"/> when its revocation commands an uninstall of the agents
/// installed with it, and <see cref="Revoked"/> when it does not.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InstallerKeyStatus
{
  Active = 0,
  AutoUninstalls = 1,
  Expired = 2,
  Exhausted = 3,
  Revoked = 4
}
