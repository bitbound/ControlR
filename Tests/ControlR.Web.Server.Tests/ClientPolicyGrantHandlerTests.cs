using System.Security.Claims;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Authz.Permissions;
using Microsoft.AspNetCore.Authorization;

namespace ControlR.Web.Server.Tests;

public class ClientPolicyGrantHandlerTests
{
  [Fact]
  public async Task HandleRequirementAsync_ProjectedPrincipal_GrantForOtherPolicy_StaysPending()
  {
    var handler = new ClientPolicyGrantHandler();
    var requirement = new ClientPolicyGrantRequirement(PolicyNames.RequireScriptsAnyRead);
    var context = new AuthorizationHandlerContext(
      [requirement],
      CreatePrincipal(projected: true, grantedPolicy: PolicyNames.RequireCustomersRead),
      resource: null);

    await handler.HandleAsync(context);

    Assert.False(context.HasSucceeded);
    Assert.Contains(requirement, context.PendingRequirements);
  }

  [Fact]
  public async Task HandleRequirementAsync_ProjectedPrincipal_WithGrant_Succeeds()
  {
    var handler = new ClientPolicyGrantHandler();
    var requirement = new ClientPolicyGrantRequirement(PolicyNames.RequireScriptsAnyRead);
    var context = new AuthorizationHandlerContext(
      [requirement],
      CreatePrincipal(projected: true, grantedPolicy: PolicyNames.RequireScriptsAnyRead),
      resource: null);

    await handler.HandleAsync(context);

    Assert.True(context.HasSucceeded);
  }

  [Fact]
  public async Task HandleRequirementAsync_ProjectedPrincipal_WithoutGrant_StaysPending()
  {
    var handler = new ClientPolicyGrantHandler();
    var requirement = new ClientPolicyGrantRequirement(PolicyNames.RequireScriptsAnyRead);
    var context = new AuthorizationHandlerContext(
      [requirement],
      CreatePrincipal(projected: true),
      resource: null);

    await handler.HandleAsync(context);

    Assert.False(context.HasSucceeded);
    Assert.Contains(requirement, context.PendingRequirements);
  }

  [Fact]
  public async Task HandleRequirementAsync_UnprojectedPrincipal_SucceedsWithoutGrant()
  {
    var handler = new ClientPolicyGrantHandler();
    var requirement = new ClientPolicyGrantRequirement(PolicyNames.RequireScriptsAnyRead);
    var context = new AuthorizationHandlerContext(
      [requirement],
      CreatePrincipal(projected: false),
      resource: null);

    await handler.HandleAsync(context);

    Assert.True(context.HasSucceeded);
  }

  private static ClaimsPrincipal CreatePrincipal(bool projected, string? grantedPolicy = null)
  {
    var claims = new List<Claim>
    {
      new(PrincipalClaimTypes.PrincipalType, PrincipalClaimValues.User),
      new(PrincipalClaimTypes.PrincipalId, Guid.NewGuid().ToString()),
      new(UserClaimTypes.TenantId, Guid.NewGuid().ToString())
    };

    if (projected)
    {
      claims.Add(new Claim(PermissionPolicies.ClientPolicyProjectionClaimType, "true"));
    }

    if (grantedPolicy is not null)
    {
      claims.Add(new Claim(PermissionPolicies.ClientPolicyClaimType, grantedPolicy));
    }

    return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
  }
}
