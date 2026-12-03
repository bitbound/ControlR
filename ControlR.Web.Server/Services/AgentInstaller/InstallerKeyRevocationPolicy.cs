namespace ControlR.Web.Server.Services.AgentInstaller;

/// <summary>
/// Decides what a revocation of an installer key does to the agents installed with it.
/// </summary>
public static class InstallerKeyRevocationPolicy
{
  public const string RevocationMessage = "Installer key has been revoked.";

  public static bool Uninstalls(AgentInstallerKey key) =>
    key.RevokeAutoUninstalls || key.RevokedReason == InstallerKeyRevokedReason.Compromised;
}
