using System.Text.Json.Serialization;

namespace ControlR.Libraries.Api.Contracts.Enums;

/// <summary>
/// A key reports <see cref="Limited"/> when it carries a use limit or an expiration, and <see cref="Persistent"/> when it carries neither.
/// <see cref="Unknown"/>, <see cref="UsageBased"/> and <see cref="TimeBased"/> exist only so a released caller's request still deserializes.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InstallerKeyType
{
  Unknown = 0,
  UsageBased = 1,
  TimeBased = 2,
  Persistent = 3,
  Limited = 4
}
