using System.Text.Json.Serialization;

namespace ControlR.Libraries.Api.Contracts.Enums;

/// <summary>
/// A machine-readable label for why an installer key refused an install, carried in the
/// ProblemDetails extensions of the device creation response so the agent can tell the operator
/// which fact to act on instead of parsing a sentence.
/// </summary>
/// <remarks>
/// Values are explicitly numbered with gaps so new members can be inserted without changing existing
/// wire values. The JSON name is the kebab-case <see cref="JsonStringEnumMemberNameAttribute" /> value.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InstallerKeyRejectionCause
{
  /// <summary>
  /// No cause was supplied, such as a refusal from a server predating this field.
  /// </summary>
  [JsonStringEnumMemberName("unknown")]
  Unknown = 0,

  /// <summary>
  /// No key row carries the requested id.
  /// </summary>
  [JsonStringEnumMemberName("unknown-key")]
  UnknownKey = 10,

  /// <summary>
  /// The key exists but the secret the caller supplied does not match it.
  /// </summary>
  [JsonStringEnumMemberName("invalid-secret")]
  InvalidSecret = 20,

  /// <summary>
  /// The key was revoked and its policy blocks authentication.
  /// </summary>
  [JsonStringEnumMemberName("revoked-auth-blocked")]
  RevokedAuthBlocked = 30,

  /// <summary>
  /// The key was revoked in a way that also uninstalls the agents installed with it.
  /// </summary>
  [JsonStringEnumMemberName("revoked-auto-uninstall")]
  RevokedAutoUninstall = 40,

  /// <summary>
  /// The key's expiration has passed.
  /// </summary>
  [JsonStringEnumMemberName("expired")]
  Expired = 50,

  /// <summary>
  /// The key's allowed installs are all used.
  /// </summary>
  [JsonStringEnumMemberName("uses-exhausted")]
  UsesExhausted = 60,

  /// <summary>
  /// The key row declares a limit it never carried, which only a row written before the key type
  /// became computed can look like.
  /// </summary>
  [JsonStringEnumMemberName("incomplete-key")]
  Incomplete = 70
}
