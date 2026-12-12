namespace ControlR.Web.Server.EndpointFilters;

/// <summary>
/// Refuses the mapped Identity API password login when local authentication is disabled, so the
/// bearer token endpoint honors the same switch as the interactive-login action.
/// </summary>
public class IdentityApiLoginFilter : IEndpointFilter
{
  public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocationContext, EndpointFilterDelegate next)
  {
    // Routing ignores a trailing slash, so "/api/auth/login/" selects the same endpoint and reaches
    // this filter. Without normalizing, that request falls through to the framework's own handler,
    // which knows nothing about the local authentication switch.
    var path = invocationContext.HttpContext.Request.Path.Value?.TrimEnd('/');
    if (!string.Equals(path, $"{HttpConstants.Internal.AuthEndpoint}/login", StringComparison.OrdinalIgnoreCase))
    {
      return await next(invocationContext);
    }

    var appOptions = invocationContext.HttpContext.RequestServices
      .GetRequiredService<IOptionsMonitor<AppOptions>>();

    if (appOptions.CurrentValue.DisableLocalAuth)
    {
      return Results.NotFound();
    }

    return await next(invocationContext);
  }
}
