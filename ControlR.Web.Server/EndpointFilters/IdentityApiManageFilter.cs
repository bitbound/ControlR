using ControlR.Web.Server.Authn;

namespace ControlR.Web.Server.EndpointFilters;

/// <summary>
/// Refuses Identity API account management for credential sessions.
/// </summary>
public class IdentityApiManageFilter : IEndpointFilter
{
  public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocationContext, EndpointFilterDelegate next)
  {
    if (!invocationContext.HttpContext.Request.Path.StartsWithSegments($"{HttpConstants.Internal.AuthEndpoint}/manage"))
    {
      return await next(invocationContext);
    }

    if (invocationContext.HttpContext.User.HasClaim(claim => claim.Type == PrincipalClaimTypes.CredentialId))
    {
      return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    return await next(invocationContext);
  }
}
