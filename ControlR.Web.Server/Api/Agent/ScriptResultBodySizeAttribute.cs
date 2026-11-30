using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ControlR.Web.Server.Api.Agent;

/// <summary>
/// Sets the intake endpoint's max request body size before the body is read, since the server-wide
/// limit is far smaller than a script's output can be.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public class ScriptResultBodySizeAttribute : Attribute, IAsyncResourceFilter
{
  public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
  {
    var feature = context.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (feature is { IsReadOnly: false })
    {
      var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<AppOptions>>();
      feature.MaxRequestBodySize = options.Value.MaxScriptResultSize > 0
        ? options.Value.MaxScriptResultSize
        : null;
    }

    await next();
  }
}
