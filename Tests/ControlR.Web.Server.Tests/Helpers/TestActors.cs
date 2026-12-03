using System.Security.Claims;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Authz.Permissions;

namespace ControlR.Web.Server.Tests.Helpers;

/// <summary>
/// Builds the <see cref="PrincipalDescriptor"/> actors and <see cref="ClaimsPrincipal"/> callers
/// that tests supply to services that authorize themselves.
/// </summary>
public static class TestActors
{
  /// <summary>
  /// A server service-account actor, used when the test has the account provision itself.
  /// </summary>
  public static PrincipalDescriptor ServerServiceAccount(Guid principalId) =>
    new(PrincipalType.ServerServiceAccount, principalId, null);

  /// <summary>
  /// A human-user actor. Pass <paramref name="principalId"/> to pin the id when the test correlates
  /// the audit row back to a known user; otherwise a throwaway id is used.
  /// </summary>
  public static PrincipalDescriptor User(Guid? principalId = null) =>
    new(PrincipalType.User, principalId ?? Guid.NewGuid(), null);

  /// <summary>
  /// A human-user caller carrying the principal type, id, and tenant claims the authentication
  /// handlers emit.
  /// </summary>
  public static ClaimsPrincipal UserPrincipal(Guid principalId, Guid tenantId) =>
    new(new ClaimsIdentity([
      new Claim(PrincipalClaimTypes.PrincipalType, PrincipalClaimValues.User),
      new Claim(PrincipalClaimTypes.PrincipalId, principalId.ToString()),
      new Claim(UserClaimTypes.TenantId, tenantId.ToString()),
    ], "TestAuth"));
}
