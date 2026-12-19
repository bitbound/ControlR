namespace ControlR.Web.Server.Services.WebRtc;

public interface ICloudflareTurnApi
{
  /// <summary>
  /// Requests a fresh set of short-lived credentials from the Cloudflare TURN REST API.
  /// </summary>
  Task<IReadOnlyList<IceServerInfo>> GenerateIceServersAsync(string keyId, string apiToken, TimeSpan ttl, CancellationToken cancellationToken);
}
