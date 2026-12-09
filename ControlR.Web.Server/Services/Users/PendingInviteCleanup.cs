namespace ControlR.Web.Server.Services.Users;

// An invite row is matched by email alone, so a row that outlives its user makes the next account
// for that address count as invited. Every route that deletes a user clears them first.
internal static class PendingInviteCleanup
{
  public static async Task RemoveForUserAsync(
    AppDb db,
    Guid tenantId,
    string? email,
    CancellationToken cancellationToken)
  {
    var normalizedEmail = (email ?? string.Empty).Trim().ToLower();
    var invites = await db.TenantInvites
      .Where(x => x.TenantId == tenantId && x.InviteeEmail == normalizedEmail)
      .ToListAsync(cancellationToken);

    if (invites.Count > 0)
    {
      db.TenantInvites.RemoveRange(invites);
      await db.SaveChangesAsync(cancellationToken);
    }
  }
}
