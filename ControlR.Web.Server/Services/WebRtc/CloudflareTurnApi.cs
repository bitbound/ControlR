using System.Text.Json;

namespace ControlR.Web.Server.Services.WebRtc;

// A thin client over the Cloudflare Realtime TURN REST API. Only generate-ice-servers is used;
// the older generate endpoint returns a single object and lists two ports, which Cloudflare
// itself steers new integrations away from.
public sealed class CloudflareTurnApi(HttpClient httpClient, ILogger<CloudflareTurnApi> logger) : ICloudflareTurnApi
{
  public const string BaseUrl = "https://rtc.live.cloudflare.com";

  // Cloudflare rejects a ttl outside this window, so a misconfiguration fails closed rather than
  // minting a credential no peer will ever accept.
  private const int MaxTtlSeconds = 172_800;
  private const int MinTtlSeconds = 60;

  public async Task<IReadOnlyList<IceServerInfo>> GenerateIceServersAsync(
      string keyId,
      string apiToken,
      TimeSpan ttl,
      CancellationToken cancellationToken)
  {
    var ttlSeconds = (int)Math.Clamp(ttl.TotalSeconds, MinTtlSeconds, MaxTtlSeconds);
    var request = new HttpRequestMessage(
        HttpMethod.Post,
        $"/v1/turn/keys/{Uri.EscapeDataString(keyId)}/credentials/generate-ice-servers")
    {
      Content = JsonContent.Create(new { ttl = ttlSeconds }),
    };
    request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {apiToken}");

    using var response = await httpClient.SendAsync(request, cancellationToken);
    if (!response.IsSuccessStatusCode)
    {
      // The token and key are set but the request was refused, which is an operator-facing
      // misconfiguration rather than a peer problem, so it is logged before the caller falls back.
      logger.LogError(
          "Cloudflare TURN credential generation failed with status {Status} for key {KeyId}.",
          (int)response.StatusCode,
          keyId);
      response.EnsureSuccessStatusCode();
    }

    using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
    if (!document.RootElement.TryGetProperty("iceServers", out var servers) || servers.ValueKind != JsonValueKind.Array)
    {
      logger.LogWarning("Cloudflare TURN credential generation returned no iceServers array for key {KeyId}.", keyId);
      return [];
    }

    var result = new List<IceServerInfo>();
    foreach (var server in servers.EnumerateArray())
    {
      var urls = ReadUrls(server);
      if (urls.Count == 0)
      {
        continue;
      }

      result.Add(new IceServerInfo(
          urls,
          ReadOptionalString(server, "username"),
          ReadOptionalString(server, "credential")));
    }

    return result;
  }

  private static string? ReadOptionalString(JsonElement server, string property)
  {
    return server.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
        ? value.GetString()
        : null;
  }

  private static IReadOnlyList<string> ReadUrls(JsonElement server)
  {
    if (!server.TryGetProperty("urls", out var urls))
    {
      return [];
    }

    return urls.ValueKind switch
    {
      JsonValueKind.String => [urls.GetString()!],
      JsonValueKind.Array => [.. urls.EnumerateArray().Where(u => u.ValueKind == JsonValueKind.String).Select(u => u.GetString()!)],
      _ => [],
    };
  }
}
