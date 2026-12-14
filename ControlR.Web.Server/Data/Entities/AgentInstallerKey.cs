using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using ControlR.Web.Server.Data.Entities.Bases;

namespace ControlR.Web.Server.Data.Entities;

public class AgentInstallerKey : TenantEntityBase
{
    public uint? AllowedUses { get; set; }
    public bool AutoDelete { get; set; }
    public Guid CreatorId { get; set; }
    public InstallerKeyCreatorKind CreatorKind { get; set; }
    public DateTimeOffset? Expiration { get; set; }

    [StringLength(200)]
    public string? FriendlyName { get; set; }

    [ProtectedPersonalData]
    public required string HashedKey { get; set; }

    [NotMapped]
    public InstallerKeyType KeyType => AllowedUses.HasValue || Expiration.HasValue
      ? InstallerKeyType.Limited
      : InstallerKeyType.Persistent;
    public bool RevokeAutoUninstalls { get; set; }
    public bool RevokeBlocksAuth { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public InstallerKeyRevokedReason? RevokedReason { get; set; }
    public ICollection<AgentInstallerKeyUsage> Usages { get; set; } = [];

    // The durable install count. Usage rows are purgeable history; this is what the allowance is checked against.
    public int UsedCount { get; set; }
}
