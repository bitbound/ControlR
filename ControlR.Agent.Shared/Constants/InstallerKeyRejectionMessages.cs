using System.Text.Json;
using ControlR.Libraries.Api.Contracts.Constants;

namespace ControlR.Agent.Shared.Constants;

/// <summary>
/// What the installer tells the person at the machine about a refused installer key. The agent owns
/// these sentences; the server's own reason is only the fallback for a cause this build doesn't know.
/// </summary>
internal static class InstallerKeyRejectionMessages
{
  public static string? Describe(IReadOnlyDictionary<string, string?>? extensions)
  {
    if (extensions is null ||
        !extensions.TryGetValue(ProblemDetailsExtensionKeys.InstallerKeyRejectionCause, out var token) ||
        token is null)
    {
      return null;
    }

    InstallerKeyRejectionCause? cause;
    try
    {
      cause = JsonSerializer.Deserialize<InstallerKeyRejectionCause>($"\"{token}\"");
    }
    catch (JsonException)
    {
      return null;
    }

    return cause switch
    {
      InstallerKeyRejectionCause.UnknownKey => "The installer key is no longer recognized by the server.",
      InstallerKeyRejectionCause.InvalidSecret => "The installer key secret is wrong. Re-copy the key from the server.",
      InstallerKeyRejectionCause.RevokedAuthBlocked => "An administrator revoked the installer key.",
      InstallerKeyRejectionCause.RevokedAutoUninstall => "An administrator revoked the installer key and ordered its agents uninstalled.",
      InstallerKeyRejectionCause.Expired => "The installer key has expired.",
      InstallerKeyRejectionCause.UsesExhausted => "The installer key has already been used for every install it allows.",
      InstallerKeyRejectionCause.Incomplete => "The installer key is incomplete on the server. Create a new key.",
      _ => null,
    };
  }
}
