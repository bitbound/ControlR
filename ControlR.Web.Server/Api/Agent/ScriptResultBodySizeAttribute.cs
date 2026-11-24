using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ControlR.Web.Server.Api.Agent;

/// <summary>
/// Sets the intake endpoint's max request body size from configuration before the body is read. A result
/// carries truncated output, so the limit is configurable per endpoint rather than fixed app-wide. An
/// unset or non-positive value leaves the server default in place.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public class ScriptResultBodySizeAttribute : Attribute, IAsyncResourceFilter
{
  public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
  {
    var feature = context.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (feature is { IsReadOnly: false })
    {
      var configuration = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
      var maxBytes = configuration.GetValue<long?>("ScriptResultIntake:MaxRequestBodyBytes");
      if (maxBytes is > 0)
      {
        feature.MaxRequestBodySize = maxBytes;
      }
    }

    await next();
  }
}