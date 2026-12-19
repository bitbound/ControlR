namespace ControlR.Web.Server.Services.WebRtc;

public interface IIceServerProvider
{
  /// <summary>
  /// ICE servers for a WebRTC session, from the first configured provider that answers:
  /// Cloudflare, then the self-hosted server with a minted credential, then the static list.
  /// </summary>
  Task<IReadOnlyList<IceServerInfo>> GetIceServers(CancellationToken cancellationToken = default);
}
