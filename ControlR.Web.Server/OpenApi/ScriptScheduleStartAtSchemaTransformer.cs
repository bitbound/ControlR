using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace ControlR.Web.Server.OpenApi;

public class ScriptScheduleStartAtSchemaTransformer : IOpenApiSchemaTransformer
{
  private const string StartAtDescription =
    "Wall clock time in the schedule's timeZoneId, so it carries no offset and no Z suffix, and a value with either is rejected.";
  private const string StartAtPattern = @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d+)?)?$";

  public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
  {
    var property = context.JsonPropertyInfo;
    if (property is null ||
        !string.Equals(property.Name, "startAt", StringComparison.OrdinalIgnoreCase) ||
        !IsScheduleDto(property.DeclaringType))
    {
      return Task.CompletedTask;
    }

    // The date-time format means RFC 3339, which requires an offset this field must never carry.
    schema.Format = null;
    schema.Pattern = StartAtPattern;
    schema.Description = StartAtDescription;
    return Task.CompletedTask;
  }

  private static bool IsScheduleDto(Type? declaringType)
    => declaringType == typeof(ScriptScheduleCreateRequestDto) ||
       declaringType == typeof(ScriptScheduleUpdateRequestDto) ||
       declaringType == typeof(ScriptScheduleDto);
}
