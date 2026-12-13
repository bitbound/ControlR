namespace ControlR.Web.Server.Services.AgentInstaller;

/// <summary>
/// Decides what a revocation of an installer key does to the agents installed with it.
/// </summary>
public static class InstallerKeyRevocationPolicy
{
  public const string RevocationMessage = "Installer key has been revoked.";

  /// <summary>
  /// Whether a revoked key refuses the agents installed with it: one that orders an uninstall, or one
  /// whose revocation blocks auth at the next handshake. The pull and the result upload both refuse a
  /// device under it, so a revoked device cannot hand back a result either.
  /// </summary>
  public static bool BlocksAgents(AgentInstallerKey key) =>
    key.RevokedAt is not null && (Uninstalls(key) || key.RevokeBlocksAuth);

  public static bool Uninstalls(AgentInstallerKey key) =>
    Uninstalls(key.RevokeAutoUninstalls, key.RevokedReason);

  public static bool Uninstalls(bool revokeAutoUninstalls, InstallerKeyRevokedReason? revokedReason) =>
    revokeAutoUninstalls || revokedReason == InstallerKeyRevokedReason.Compromised;
}
