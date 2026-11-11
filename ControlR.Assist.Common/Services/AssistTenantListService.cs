using System.Net.Http.Json;
using System.Text.Json.Serialization;
using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.PublicTenants;
using ControlR.Libraries.Shared.Primitives;
using Microsoft.Extensions.Logging;

namespace ControlR.Assist.Services;

/// <summary>
/// Reads the tenant list a server publishes for unauthenticated callers, so the app can ask which
/// tenant to connect to before a session exists. Nothing has signed in at that point, which is why
/// this reads over its own <see cref="HttpClient"/> instead of the API client.
/// </summary>
public interface IAssistTenantListService
{
  /// <summary>
  /// Gets the tenants <paramref name="serverUri"/> offers. A successful result carries the offered
  /// entries, and an empty list there means the server answered and offers nothing. A failed result
  /// means the server could not be reached, answered unsuccessfully, or sent a body that is not a
  /// tenant list. Cancellation on the caller's token propagates instead of becoming a failure.
  /// </summary>
  Task<Result<IReadOnlyList<PublicTenantDto>>> GetTenantsAsync(Uri serverUri, CancellationToken cancellationToken);
}

public sealed class AssistTenantListService(
  HttpClient httpClient,
  ILogger<AssistTenantListService> logger) : IAssistTenantListService
{
  private readonly HttpClient _httpClient = httpClient;
  private readonly ILogger<AssistTenantListService> _logger = logger;

  public async Task<Result<IReadOnlyList<PublicTenantDto>>> GetTenantsAsync(
    Uri serverUri,
    CancellationToken cancellationToken)
  {
    ArgumentNullException.ThrowIfNull(serverUri);

    try
    {
      // The endpoint path is rooted, so it replaces any path the server Uri happens to carry.
      var requestUri = new Uri(serverUri, HttpConstants.V1.PublicTenantsEndpoint);
      var response = await _httpClient.GetFromJsonAsync(
        requestUri,
        AssistTenantListJsonContext.Default.PublicTenantsResponseDto,
        cancellationToken).ConfigureAwait(false);

      if (response is null)
      {
        _logger.LogWarning("The tenant list request to {ServerUri} returned no body.", serverUri);
        return Result.Fail<IReadOnlyList<PublicTenantDto>>("The server returned no tenant list.");
      }

      // A body that omits items arrives as the initialized empty list, so an offer list with no
      // tenants stays a success and the caller decides what to say about it.
      return Result.Ok<IReadOnlyList<PublicTenantDto>>(response.Items);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      // The caller gave up on the connect. Turning that into a failure would report a healthy
      // server as an unreachable one.
      throw;
    }
    catch (Exception ex)
    {
      // A non-success status throws HttpRequestException out of GetFromJsonAsync, along with an
      // unreachable host and a body that is not JSON. None of them leave the app with a list.
      _logger.LogWarning(ex, "Failed to read the tenant list from {ServerUri}.", serverUri);
      return Result.Fail<IReadOnlyList<PublicTenantDto>>(ex);
    }
  }
}

/// <summary>
/// Source generation keeps the trim analyzers satisfied the way <see cref="AssistSettingsJsonContext"/>
/// does for settings. The case-insensitive option is what matches the camelCase names the server
/// serves this body with.
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(PublicTenantsResponseDto))]
internal partial class AssistTenantListJsonContext : JsonSerializerContext;
