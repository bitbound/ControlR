using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ControlR.Web.Server.Api.Agent;

/// <summary>
/// Sets the intake endpoint's max request body size before the body is read. A result carries output the
/// agent already truncated, so the endpoint uses a small bounded cap rather than the server-wide limit.
/// Configuration can raise or lower it; an unset or non-positive value falls back to the default cap.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public class ScriptResultBodySizeAttribute : Attribute, IAsyncResourceFilter
{
  private const long DefaultMaxRequestBodyBytes = 1_048_576;

  public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
  {
    var feature = context.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (feature is { IsReadOnly: false })
    {
      var configuration = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
      var configured = configuration.GetValue<long?>("ScriptResultIntake:MaxRequestBodyBytes");
      feature.MaxRequestBodySize = configured is > 0 ? configured.Value : DefaultMaxRequestBodyBytes;
    }

    await next();
  }
}
