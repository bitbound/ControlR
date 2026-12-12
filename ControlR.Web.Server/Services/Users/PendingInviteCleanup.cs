namespace ControlR.Web.Server.Services.Users;

// An invite row identifies a person by email, so it is that person's data and goes with them. Every
// route that deletes a user clears their rows in every tenant, matching how the account claim path
// looks one up, which ignores the tenant filter and matches on email alone.
internal static class PendingInviteCleanup
{
  public static async Task RemoveForUser(
    AppDb db,
    string? email,
    CancellationToken cancellationToken)
  {
    var normalizedEmail = (email ?? string.Empty).Trim().ToLower();
    if (normalizedEmail.Length == 0)
    {
      return;
    }

    var invites = await db.TenantInvites
      .IgnoreQueryFilters()
      .Where(x => x.InviteeEmail == normalizedEmail)
      .ToListAsync(cancellationToken);

    if (invites.Count > 0)
    {
      db.TenantInvites.RemoveRange(invites);
      await db.SaveChangesAsync(cancellationToken);
    }
  }
}
