using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ControlR.Web.Server.Api.Agent;

/// <summary>
/// Sets the intake endpoint's max request body size before the body is read. A result carries output the
/// agent already truncated, so the endpoint uses a small bounded cap rather than the server-wide limit.
/// <see cref="ScriptResultIntakeOptions"/> owns the value and its default.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public class ScriptResultBodySizeAttribute : Attribute, IAsyncResourceFilter
{
  public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
  {
    var feature = context.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (feature is { IsReadOnly: false })
    {
      var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<ScriptResultIntakeOptions>>();
      feature.MaxRequestBodySize = options.Value.MaxRequestBodyBytes > 0
        ? options.Value.MaxRequestBodyBytes
        : ScriptResultIntakeOptions.DefaultMaxRequestBodyBytes;
    }

    await next();
  }
}
