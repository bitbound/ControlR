using System.Security.Claims;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Services.Authorization;

namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// The read and write gates shared by the script and folder libraries. A null owner is the tenant
/// library, a non-null owner is that user's personal library. Kept in one place so the ownership
/// rules cannot drift between the two controllers.
/// </summary>
public interface IScriptLibraryAccess
{
  Task<ScriptReadAccess> GetReadAccessAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken);

  Task<bool> CanReadAsync(ClaimsPrincipal user, Guid tenantId, Guid? ownerId, CancellationToken cancellationToken);

  /// <summary>
  /// Whether the caller may mutate a row in the given library. Tenant rows need
  /// <paramref name="tenantPermission"/>, the caller's own personal rows need self-write, and nobody
  /// may mutate another user's personal library.
  /// </summary>
  Task<bool> CanMutateAsync(
    ClaimsPrincipal user,
    Guid tenantId,
    Guid? ownerId,
    string tenantPermission,
    CancellationToken cancellationToken);
}

/// <summary>
/// Which libraries the caller may read: the tenant library, their own personal library, and other
/// users' personal libraries.
/// </summary>
public sealed record ScriptReadAccess(bool Tenant, bool Own, bool Others);

/// <inheritdoc cref="IScriptLibraryAccess"/>
public sealed class ScriptLibraryAccess(
  IPermissionEvaluator permissionEvaluator,
  IResourceDescriptorFactory resourceFactory) : IScriptLibraryAccess
{
  private readonly IPermissionEvaluator _permissionEvaluator = permissionEvaluator;
  private readonly IResourceDescriptorFactory _resourceFactory = resourceFactory;

  public async Task<ScriptReadAccess> GetReadAccessAsync(
    ClaimsPrincipal user,
    Guid tenantId,
    CancellationToken cancellationToken)
  {
    // Server principals reach every library by their cross-tenant contract.
    if (user.IsServerPrincipal())
    {
      return new ScriptReadAccess(true, true, true);
    }

    if (user.ToPrincipalDescriptor() is not { } principal)
    {
      return new ScriptReadAccess(false, false, false);
    }

    var decisions = await _permissionEvaluator.EvaluateMany(
      principal,
      [PermissionNames.TenantScriptsRead, PermissionNames.TenantScriptsSelfWrite, PermissionNames.TenantScriptsOthersRead],
      _resourceFactory.CreateTenant(tenantId),
      cancellationToken);

    return new ScriptReadAccess(
      decisions[PermissionNames.TenantScriptsRead].Allowed,
      decisions[PermissionNames.TenantScriptsSelfWrite].Allowed,
      decisions[PermissionNames.TenantScriptsOthersRead].Allowed);
  }

  public async Task<bool> CanReadAsync(
    ClaimsPrincipal user,
    Guid tenantId,
    Guid? ownerId,
    CancellationToken cancellationToken)
  {
    var access = await GetReadAccessAsync(user, tenantId, cancellationToken);
    var callerId = user.TryGetUserId(out var userId) ? userId : Guid.Empty;

    return ownerId is null
      ? access.Tenant
      : ownerId == callerId ? access.Own : access.Others;
  }

  public async Task<bool> CanMutateAsync(
    ClaimsPrincipal user,
    Guid tenantId,
    Guid? ownerId,
    string tenantPermission,
    CancellationToken cancellationToken)
  {
    if (ownerId is not null)
    {
      // Only the owner may mutate a personal row. A principal with no user id (a server or tenant
      // service account) owns no personal library, so it cannot mutate one either.
      if (!user.TryGetUserId(out var callerId) || ownerId != callerId)
      {
        return false;
      }

      return await HasTenantPermissionAsync(user, tenantId, PermissionNames.TenantScriptsSelfWrite, cancellationToken);
    }

    return await HasTenantPermissionAsync(user, tenantId, tenantPermission, cancellationToken);
  }

  private async Task<bool> HasTenantPermissionAsync(
    ClaimsPrincipal user,
    Guid tenantId,
    string permissionName,
    CancellationToken cancellationToken)
  {
    if (user.IsServerPrincipal())
    {
      return true;
    }

    if (user.ToPrincipalDescriptor() is not { } principal)
    {
      return false;
    }

    var decision = await _permissionEvaluator.Evaluate(
      principal,
      permissionName,
      _resourceFactory.CreateTenant(tenantId),
      cancellationToken);

    return decision.Allowed;
  }
}
