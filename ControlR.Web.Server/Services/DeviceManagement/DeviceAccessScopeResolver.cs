using System.Security.Claims;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Services.Authorization;
using ControlR.Web.Server.Services.Authorization.PermissionRules;

namespace ControlR.Web.Server.Services.DeviceManagement;

public interface IDeviceAccessScopeResolver
{
  /// <summary>
  /// The devices the principal reaches under one permission. The permission must accept the same
  /// scope kinds as <see cref="PermissionNames.DeviceRead"/>, because the scope this returns is built
  /// from device, group, customer, tenant and server ids alone.
  /// </summary>
  Task<DeviceAccessScope> Resolve(
    ClaimsPrincipal user,
    CancellationToken cancellationToken = default,
    string permissionName = PermissionNames.DeviceRead);
}

public sealed class DeviceAccessScopeResolver(
  IPermissionEvaluationContextLoader contextLoader) : IDeviceAccessScopeResolver
{
  private readonly IPermissionEvaluationContextLoader _contextLoader = contextLoader;

  public async Task<DeviceAccessScope> Resolve(
    ClaimsPrincipal user,
    CancellationToken cancellationToken = default,
    string permissionName = PermissionNames.DeviceRead)
  {
    if (user.FindFirst(UserClaimTypes.AuthenticationMethod)?.Value ==
        PrincipalClaimValues.LogonTokenMethod &&
        (!Guid.TryParse(
           user.FindFirst(PrincipalClaimTypes.CredentialId)?.Value,
           out _) ||
         !Guid.TryParse(
           user.FindFirst(UserClaimTypes.DeviceSessionScope)?.Value,
           out _)))
    {
      return DeviceAccessScope.None();
    }

    var principal = user.ToPrincipalDescriptor();
    if (principal is null)
    {
      return DeviceAccessScope.None();
    }

    var context = await _contextLoader.Load(principal, cancellationToken);
    if (context.ServerBypass)
    {
      return DeviceAccessScope.ServerWide();
    }

    var permissionRules = context.EffectiveRules
      .Where(rule => rule.PermissionName == permissionName)
      .ToList();
    if (permissionRules.Count == 0)
    {
      return DeviceAccessScope.None();
    }

    if (principal.CredentialType == CredentialType.LogonToken)
    {
      if (!principal.CredentialId.HasValue || !principal.DeviceScopeId.HasValue)
      {
        return DeviceAccessScope.None();
      }

      var deviceRules = permissionRules
        .Where(rule => rule.ScopeKind == PermissionScopeKind.Device &&
                       rule.ScopeId == principal.DeviceScopeId.Value)
        .ToList();
      if (deviceRules.Any(rule => rule.Effect == PermissionEffect.Deny) ||
          !deviceRules.Any(rule => rule.Effect == PermissionEffect.Allow))
      {
        return DeviceAccessScope.None();
      }

      return DeviceAccessScope.Create(
        principal.TenantId,
        false,
        [],
        [],
        [],
        [principal.DeviceScopeId.Value],
        [],
        [],
        [],
        []);
    }

    var scope = BuildScope(permissionRules, principal.TenantId);
    if (context.HasExplicitPatScope)
    {
      var ownerScope = BuildScope(context.OwnerRules
        .Where(rule => rule.PermissionName == permissionName)
        .ToList(),
        principal.TenantId);
      return scope.RequireOwnerScope(ownerScope);
    }

    return scope;
  }

  private static DeviceAccessScope BuildScope(
    IReadOnlyCollection<PermissionRule> rules,
    Guid? tenantBoundaryId)
  {
    var allows = rules
      .Where(rule => rule.Effect == PermissionEffect.Allow)
      .ToList();
    if (allows.Count == 0)
    {
      return DeviceAccessScope.None();
    }

    var denies = rules
      .Where(rule => rule.Effect == PermissionEffect.Deny)
      .ToList();

    return DeviceAccessScope.Create(
      tenantBoundaryId,
      allows.Any(rule => rule.ScopeKind == PermissionScopeKind.Server),
      ScopeIds(allows, PermissionScopeKind.Tenant),
      ScopeIds(allows, PermissionScopeKind.DeviceGroup),
      ScopeIds(allows, PermissionScopeKind.CustomerTenant),
      ScopeIds(allows, PermissionScopeKind.Device),
      denies.Any(rule => rule.ScopeKind == PermissionScopeKind.Server)
        ? [Guid.Empty]
        : ScopeIds(denies, PermissionScopeKind.Tenant),
      ScopeIds(denies, PermissionScopeKind.DeviceGroup),
      ScopeIds(denies, PermissionScopeKind.CustomerTenant),
      ScopeIds(denies, PermissionScopeKind.Device));
  }

  private static IReadOnlyCollection<Guid> ScopeIds(
    IReadOnlyCollection<PermissionRule> rules,
    PermissionScopeKind scopeKind) =>
    rules
      .Where(rule => rule.ScopeKind == scopeKind && rule.ScopeId.HasValue)
      .Select(rule => rule.ScopeId.GetValueOrDefault())
      .Distinct()
      .ToList();
}
