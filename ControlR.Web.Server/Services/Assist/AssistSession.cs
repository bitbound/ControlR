
namespace ControlR.Web.Server.Services.Assist;

/// <summary>
/// A customer's assist session. The code and the customer's own connection live here; everything
/// about a technician lives in the viewers.
/// <c>TenantId</c> is null until a technician joins, and the joining technician's own claim supplies
/// it. The customer's app is anonymous and never names a tenant. The binding is provisional while
/// nobody has been approved: a requester who is declined, cancels, or expires leaves the code free
/// for the technician the customer actually meant. <c>HasApprovedViewer</c> is what makes it
/// permanent, so a session the customer let someone into keeps its tenant after everyone leaves.
/// <c>Status</c> is derived from the viewers rather than stored alongside them: Active while any
/// viewer is Active, otherwise WaitingForViewer. It only moves when that boundary is crossed, which
/// is what keeps a technician who keeps rejoining a pending session from resetting the code's waiting
/// expiry onto the long session clock.
/// </summary>
public sealed record AssistSession(
  Guid SessionId,
  Guid? TenantId,
  string Code,
  string AssistConnectionId,
  AssistSessionStatus Status,
  DateTimeOffset CreatedAt,
  DateTimeOffset StatusChangedAt,
  IReadOnlyList<AssistViewer> Viewers,
  bool HasApprovedViewer = false);
