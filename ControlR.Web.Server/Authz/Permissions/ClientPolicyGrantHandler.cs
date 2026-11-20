namespace ControlR.Web.Server.Authz.Permissions;

/// <summary>
/// Answers client policies from the projection for Blazor renders, matching the WASM client's
/// claim-based policies, so presentation filters such as the experimental hiding live only in
/// <see cref="Services.Authorization.PermissionEvaluator.GetGrantedPolicies"/>.
/// </summary>
/// <remarks>
/// A projected principal without the grant leaves the requirement pending. Requirements compose
/// with AND, so the policy fails even when the permission requirement succeeds.
/// </remarks>
public class ClientPolicyGrantHandler : AuthorizationHandler<ClientPolicyGrantRequirement>
{
  protected override Task HandleRequirementAsync(
    AuthorizationHandlerContext context,
    ClientPolicyGrantRequirement requirement)
  {
    if (!context.User.HasClaim(PermissionPolicies.ClientPolicyProjectionClaimType, "true") ||
      context.User.HasClaim(PermissionPolicies.ClientPolicyClaimType, requirement.PolicyName))
    {
      context.Succeed(requirement);
    }

    return Task.CompletedTask;
  }
}
