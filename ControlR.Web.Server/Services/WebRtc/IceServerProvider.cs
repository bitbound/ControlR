using ControlR.WebRtc.Turn;

namespace ControlR.Web.Server.Services.WebRtc;

// The owner's provider chain from the earlier TURN REST API, with Cloudflare replacing Twilio and
// Metered. The first provider that is configured and answers wins, and a provider that throws
// costs only a log entry before the next one is tried.
public sealed class IceServerProvider(
    IOptionsMonitor<WebRtcOptions> options,
    ICloudflareTurnApi cloudflareTurnApi,
    IPublicUrlProvider publicUrlProvider,
    TimeProvider timeProvider,
    ILogger<IceServerProvider> logger) : IIceServerProvider
{
  private readonly ICloudflareTurnApi _cloudflareTurnApi = cloudflareTurnApi;
  private readonly ILogger<IceServerProvider> _logger = logger;
  private readonly IOptionsMonitor<WebRtcOptions> _options = options;
  private readonly IPublicUrlProvider _publicUrlProvider = publicUrlProvider;
  private readonly TimeProvider _timeProvider = timeProvider;

  public async Task<IReadOnlyList<IceServerInfo>> GetIceServers(CancellationToken cancellationToken = default)
  {
    var opts = _options.CurrentValue;

    if (!string.IsNullOrWhiteSpace(opts.CloudflareTurnApiToken) && !string.IsNullOrWhiteSpace(opts.CloudflareTurnKeyId))
    {
      var servers = await TryGetCloudflareServersAsync(opts, cancellationToken);
      if (servers.Count > 0)
      {
        return servers;
      }
    }

    if (!string.IsNullOrWhiteSpace(opts.TurnSecret) && TryGetTurnHost(opts) is { } host)
    {
      var url = $"turn:{host}:{opts.TurnPort}";
      if (!TurnServerUrl.TryParse(url, out _))
      {
        _logger.LogError("TURN host {Host} and port {Port} do not form a valid turn: URL, falling back to the static servers.", host, opts.TurnPort);
      }
      else if (TryMintTurnServerInfo(opts.TurnSecret, opts.TurnUsername, opts.TurnCredentialLifetime, url) is { } minted)
      {
        return [minted];
      }
    }

    var staticServers = opts.IceServers
        .Where(server => server.Urls.Count > 0)
        .Select(server => new IceServerInfo(server.Urls, server.Username, server.Credential))
        .ToList();

    if (staticServers.Count == 0)
    {
      _logger.LogWarning("No ICE server provider configured.");
    }

    return staticServers;
  }

  private async Task<IReadOnlyList<IceServerInfo>> TryGetCloudflareServersAsync(WebRtcOptions opts, CancellationToken cancellationToken)
  {
    try
    {
      return await _cloudflareTurnApi.GenerateIceServersAsync(
          opts.CloudflareTurnKeyId!,
          opts.CloudflareTurnApiToken!,
          opts.CloudflareTurnTtl,
          cancellationToken);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      throw;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while getting Cloudflare TURN ICE servers.");
      return [];
    }
  }

  // The host must not come from the request, where a forged Host header would aim every client at
  // an attacker's relay. Only the two configured origins are trusted.
  private string? TryGetTurnHost(WebRtcOptions opts)
  {
    if (!string.IsNullOrWhiteSpace(opts.TurnHost))
    {
      return opts.TurnHost;
    }

    if (_publicUrlProvider.TryGetBaseUrl() is { } baseUrl && Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
    {
      return uri.Host;
    }

    _logger.LogError("No TURN host configured and no trustworthy public origin. Unable to provide self-hosted TURN ICE servers.");
    return null;
  }

  private IceServerInfo? TryMintTurnServerInfo(string secret, string? username, TimeSpan lifetime, string url)
  {
    try
    {
      var credentials = TurnLongTermCredentials.Generate(secret, username, lifetime, _timeProvider.GetUtcNow());
      return new IceServerInfo([url], credentials.Username, credentials.Password);
    }
    catch (ArgumentException ex)
    {
      _logger.LogError(ex, "The configured TURN credential settings are unusable, falling back to the static servers.");
      return null;
    }
  }
}
