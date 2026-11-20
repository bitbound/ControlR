namespace ControlR.Web.Server.Authz.Permissions;

/// <summary>
/// Presentation half of a client policy, composed alongside the permission requirement.
/// Satisfied when the principal carries the policy's projected grant, or carries no projection
/// at all, which leaves the permission requirement to decide alone for API requests.
/// </summary>
public sealed class ClientPolicyGrantRequirement(string policyName) : IAuthorizationRequirement
{
  public string PolicyName { get; } = policyName;
}
