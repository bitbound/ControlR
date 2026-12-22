# Wiring the library into the ControlR server

`ControlR.WebRtc` has no caller on `main`. A complete server integration was built beside it and left out when the library merged, because it maps a new hub and a new endpoint on every server. This file carries every piece of that integration, so adding it later is a copy job.

The same code with its tests is on the `webrtc-server-wiring` branch at commit `90efb8bf`. Every file shown below is the branch's version, unchanged. The registration snippets are the lines the branch added.

The example's own `WebRtcChat.SignalingServer` is not this. It is an unauthenticated room relay for testing the library, and it shows none of what follows.

## How it works

1. Two peers agree on a session id out of band. The subsystem that pairs them creates the id, and it must be unguessable, because the relay gives an id to whoever joins first.
2. Both peers call `JoinWebRtcSession` on the `WebRtcSessionHub` SignalR hub. The first joiner creates the session and receives a token. The second joiner must present that token. Each joiner receives its own token.
3. The peers exchange SDP offers, answers, and trickle ICE candidates through the hub. The hub forwards each message to the caller's one peer in that session. It reads a message only far enough to refuse an oversized or misshapen one.
4. Before creating a connection, each peer calls `GET /api/v1/ice-servers`. The server returns the ICE servers, with a short-lived TURN credential when a TURN secret or the Cloudflare TURN key is configured.
5. When a peer leaves or its connection drops, the survivor receives `PeerGone` with the survivor's own token. A replacement connection presents that token to take the departed slot.

The session registry lives in memory, and the server runs as one node. A horizontal deployment must route both peers of a session to one node or move the registry behind a backplane.

## What to add

Add the groups in this order. Each one depends on the groups before it.

### 1. Contracts

`Libraries/ControlR.Libraries.Api.Contracts` holds the hub messages, the hub interfaces, and the REST DTOs, so the server, the web client, and the API client share them.

Two constants:

```csharp
// Constants/HttpConstants.cs, in the nested V1 class
public const string IceServersEndpoint = "/api/v1/ice-servers";

// Constants/AppConstants.cs
public const string WebRtcSessionHubPath = "/hubs/webrtc-session";
```

Hub messages, in `Dtos/HubDtos/`:

**`Libraries/ControlR.Libraries.Api.Contracts/Dtos/HubDtos/JoinWebRtcSessionRequestDto.cs`**

```csharp
namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <param name="SessionId">
/// The session both peers agreed on out of band. Creating the id is the calling subsystem's job.
/// The relay claims an id for whoever joins first, so an id that stands for a real pairing must be
/// unguessable, a GUID or stronger.
/// </param>
/// <param name="Token">
/// The token the currently present participant received when it joined. It gates admission, so a
/// guessed session id cannot read another pair's exchange. It does not establish ownership of the
/// id, so it keeps the exchange confidential rather than the id reserved.
/// </param>
[MessagePackObject(keyAsPropertyName: true)]
public record JoinWebRtcSessionRequestDto(string SessionId, string? Token);
```


**`Libraries/ControlR.Libraries.Api.Contracts/Dtos/HubDtos/LeaveWebRtcSessionRequestDto.cs`**

```csharp
namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

[MessagePackObject(keyAsPropertyName: true)]
public record LeaveWebRtcSessionRequestDto(string SessionId);
```


**`Libraries/ControlR.Libraries.Api.Contracts/Dtos/HubDtos/WebRtcSdpMessageDto.cs`**

```csharp
namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <param name="SessionId">The session the description belongs to.</param>
/// <param name="Type">
/// The SDP type, matched against the method it is sent with: "offer" for
/// <see cref="ControlR.Libraries.Api.Contracts.Hubs.IWebRtcSessionHub.SendSdpOffer"/>,
/// "answer" for
/// <see cref="ControlR.Libraries.Api.Contracts.Hubs.IWebRtcSessionHub.SendSdpAnswer"/>.
/// </param>
/// <param name="Sdp">The session description body.</param>
[MessagePackObject(keyAsPropertyName: true)]
public record WebRtcSdpMessageDto(string SessionId, string Type, string Sdp);
```


**`Libraries/ControlR.Libraries.Api.Contracts/Dtos/HubDtos/WebRtcIceCandidateMessageDto.cs`**

```csharp
namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <param name="SessionId">The session the candidate belongs to.</param>
/// <param name="Candidate">
/// The candidate's <c>a=candidate</c> attribute string. Null carries the end-of-candidates
/// indication, which tells the peer no more candidates are coming.
/// </param>
/// <param name="SdpMid">The media id the candidate applies to, when the sender knows it.</param>
/// <param name="SdpMLineIndex">The media line index the candidate applies to, when the sender knows it.</param>
/// <param name="UsernameFragment">The ICE username fragment for the candidate's credentials.</param>
[MessagePackObject(keyAsPropertyName: true)]
public record WebRtcIceCandidateMessageDto(
  string SessionId,
  string? Candidate,
  string? SdpMid,
  int? SdpMLineIndex,
  string? UsernameFragment);
```


**`Libraries/ControlR.Libraries.Api.Contracts/Dtos/HubDtos/WebRtcPeerGoneDto.cs`**

```csharp
namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
/// Sent to a participant when its peer left the session, by disconnect or by an explicit leave.
/// </summary>
/// <param name="SessionId">The session the caller was in. Included because one connection may hold
/// several sessions.</param>
/// <param name="OwnToken">The recipient's own token, which a replacement connection must present to
/// take the departed peer's slot.</param>
[MessagePackObject(keyAsPropertyName: true)]
public record WebRtcPeerGoneDto(string SessionId, string? OwnToken);
```


Hub interfaces, in `Hubs/`:

**`Libraries/ControlR.Libraries.Api.Contracts/Hubs/IWebRtcSessionHub.cs`**

```csharp
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Libraries.Api.Contracts.Hubs;

/// <summary>
/// Session-scoped relay that introduces two peers and conveys their SDP and trickle ICE between
/// them. The relay never decrypts or interprets the descriptions; it only refuses oversized or
/// misshapen ones. Each method reaches only the caller's one peer, so a third party sharing the
/// session id cannot siphon fingerprints or credentials.
/// </summary>
public interface IWebRtcSessionHub
{
  /// <summary>
  /// Adds the caller to a session. The first joiner creates it and gets the token it hands to its
  /// peer out of band; a later joiner must present that token. The return value is the caller's own
  /// token, which it forwards to whoever it wants as its peer. A token belongs to a participant,
  /// not to the session, so a peer that loses its connection rejoins by presenting the surviving
  /// peer's token. <see cref="Clients.IWebRtcSessionHubClient.PeerGone"/> delivers that token to
  /// the survivor as <see cref="Dtos.HubDtos.WebRtcPeerGoneDto.OwnToken"/>. Both peers should
  /// forward their own token before any drop.
  /// </summary>
  Task<HubResult<string>> JoinWebRtcSession(JoinWebRtcSessionRequestDto request);

  /// <summary>
  /// Removes the caller from a session. The session's peers are independent of the connection, so
  /// an abrupt disconnect is equivalent; this method exists for a deliberate, early exit.
  /// </summary>
  Task<HubResult> LeaveWebRtcSession(LeaveWebRtcSessionRequestDto request);

  /// <summary>
  /// Relays one trickle ICE candidate to the peer. A null candidate carries the end-of-candidates
  /// indication.
  /// </summary>
  Task<HubResult> SendIceCandidate(WebRtcIceCandidateMessageDto message);

  /// <summary>
  /// Relays an answer to the peer. The message's type must be "answer".
  /// </summary>
  Task<HubResult> SendSdpAnswer(WebRtcSdpMessageDto message);

  /// <summary>
  /// Relays an offer to the peer. The message's type must be "offer".
  /// </summary>
  Task<HubResult> SendSdpOffer(WebRtcSdpMessageDto message);
}
```


**`Libraries/ControlR.Libraries.Api.Contracts/Hubs/Clients/IWebRtcSessionHubClient.cs`**

```csharp
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Libraries.Api.Contracts.Hubs.Clients;

public interface IWebRtcSessionHubClient
{
  /// <summary>
  /// The peer left this session. The session id is included because one connection may hold
  /// several sessions.
  /// </summary>
  Task PeerGone(WebRtcPeerGoneDto dto);
  Task ReceiveIceCandidate(WebRtcIceCandidateMessageDto message);
  Task ReceiveSdpAnswer(WebRtcSdpMessageDto message);
  Task ReceiveSdpOffer(WebRtcSdpMessageDto message);
}
```


REST DTOs, in `Dtos/ServerApi/V1/IceServers/`:

**`Libraries/ControlR.Libraries.Api.Contracts/Dtos/ServerApi/V1/IceServers/IceServerDto.cs`**

```csharp
namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.IceServers;

public record IceServerDto(
  IReadOnlyList<string> Urls,
  string? Username,
  string? Credential);
```


**`Libraries/ControlR.Libraries.Api.Contracts/Dtos/ServerApi/V1/IceServers/IceServersResponseDto.cs`**

```csharp
namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.IceServers;

public record IceServersResponseDto(IReadOnlyList<IceServerDto> Items);
```


### 2. Server

`ControlR.Web.Server` references the library, because `IceServerProvider` uses its TURN credential mint:

```xml
<ProjectReference Include="..\ControlR.WebRtc\ControlR.WebRtc.csproj" />
```

Options:

**`ControlR.Web.Server/Options/WebRtcOptions.cs`**

```csharp
using ControlR.WebRtc.Turn;

namespace ControlR.Web.Server.Options;

/// <summary>
/// Configuration for the WebRTC data-channel transport: where clients find their ICE servers and
/// the shared secret used to mint time-limited TURN credentials for the self-hosted server.
/// </summary>
public class WebRtcOptions
{
  /// <summary>
  /// Section name in appsettings.json.
  /// </summary>
  public const string SectionKey = "WebRtc";

  /// <summary>
  /// The shortest lifetime the startup guard accepts for a configured mint. The mint's protocol
  /// floor is 1 s, but a credential that short expires before a client on a real network finishes
  /// ICE gathering and the Allocate round trip.
  /// </summary>
  public static readonly TimeSpan MinConfiguredCredentialLifetime = TimeSpan.FromMinutes(1);

  /// <summary>
  /// Bearer token of the Cloudflare TURN key from the Cloudflare Realtime dashboard. Together with
  /// <see cref="CloudflareTurnKeyId"/> it makes Cloudflare the first provider tried.
  /// </summary>
  public string? CloudflareTurnApiToken { get; init; }

  /// <summary>
  /// Identifier of the Cloudflare TURN key the credentials are generated under.
  /// </summary>
  public string? CloudflareTurnKeyId { get; init; }

  /// <summary>
  /// How long Cloudflare credentials last, clamped to the range Cloudflare accepts.
  /// </summary>
  public TimeSpan CloudflareTurnTtl { get; init; } = TimeSpan.FromHours(24);

  /// <summary>
  /// ICE servers handed to clients verbatim when no credential provider applies.
  /// </summary>
  public List<StaticIceServerOptions> IceServers { get; init; } = [];

  /// <summary>
  /// Lifetime of a minted shared-secret credential. With <see cref="TurnSecret"/> set, values
  /// outside <see cref="MinConfiguredCredentialLifetime"/> to
  /// <see cref="TurnLongTermCredentials.MaxLifetime"/> fail startup.
  /// </summary>
  public TimeSpan TurnCredentialLifetime { get; init; } = TimeSpan.FromMinutes(30);

  /// <summary>
  /// Host of the self-hosted TURN server. When unset, the host of the configured public base URL is used.
  /// </summary>
  public string? TurnHost { get; init; }

  /// <summary>
  /// Port of the self-hosted TURN server.
  /// </summary>
  public int TurnPort { get; init; } = 3478;

  /// <summary>
  /// Shared secret of the self-hosted TURN server: the Eturnal secret or the coTURN static auth
  /// secret. Setting it enables minting time-limited credentials.
  /// </summary>
  public string? TurnSecret { get; init; }

  /// <summary>
  /// Username part of a minted credential. The mint prefixes it with the expiry.
  /// </summary>
  public string TurnUsername { get; init; } = "controlr";
}
```


**`ControlR.Web.Server/Options/StaticIceServerOptions.cs`**

```csharp
namespace ControlR.Web.Server.Options;

/// <summary>
/// One statically configured ICE server, handed to clients as given.
/// </summary>
public class StaticIceServerOptions
{
  /// <summary>
  /// Credential password, if the URLs are a TURN realm.
  /// </summary>
  public string? Credential { get; init; }

  /// <summary>
  /// The turn:, turns:, or stun: URLs of the server.
  /// </summary>
  public List<string> Urls { get; init; } = [];

  /// <summary>
  /// Credential username, if the URLs are a TURN realm.
  /// </summary>
  public string? Username { get; init; }
}
```


Services, in `Services/WebRtc/`:

**`ControlR.Web.Server/Services/WebRtc/IceServerInfo.cs`**

```csharp
namespace ControlR.Web.Server.Services.WebRtc;

/// <summary>
/// One ICE server in the shape the WebRTC configuration dictionary takes: URLs, plus the
/// credential pair when the URLs name a TURN realm.
/// </summary>
public sealed record IceServerInfo(IReadOnlyList<string> Urls, string? Username = null, string? Credential = null)
{
  // The credential stays out of the representation, so logging a server cannot leak it.
  public override string ToString() => $"IceServerInfo {{ Urls = [{string.Join(", ", Urls)}], Username = {Username}, Credential = {(Credential is null ? "null" : "redacted")} }}";
}
```


**`ControlR.Web.Server/Services/WebRtc/IIceServerProvider.cs`**

```csharp
namespace ControlR.Web.Server.Services.WebRtc;

public interface IIceServerProvider
{
  /// <summary>
  /// ICE servers for a WebRTC session, from the first configured provider that answers:
  /// Cloudflare, then the self-hosted server with a minted credential, then the static list.
  /// </summary>
  Task<IReadOnlyList<IceServerInfo>> GetIceServers(CancellationToken cancellationToken = default);
}
```


**`ControlR.Web.Server/Services/WebRtc/ICloudflareTurnApi.cs`**

```csharp
namespace ControlR.Web.Server.Services.WebRtc;

public interface ICloudflareTurnApi
{
  /// <summary>
  /// Requests a fresh set of short-lived credentials from the Cloudflare TURN REST API.
  /// </summary>
  Task<IReadOnlyList<IceServerInfo>> GenerateIceServersAsync(string keyId, string apiToken, TimeSpan ttl, CancellationToken cancellationToken);
}
```


**`ControlR.Web.Server/Services/WebRtc/CloudflareTurnApi.cs`**

```csharp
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
```


**`ControlR.Web.Server/Services/WebRtc/IceServerProvider.cs`**

```csharp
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
```


**`ControlR.Web.Server/Services/WebRtc/WebRtcSessionRegistry.cs`**

```csharp
using System.Security.Cryptography;
using System.Text;

namespace ControlR.Web.Server.Services.WebRtc;

/// <summary>
/// The live WebRTC relay sessions on this node. Membership is connection state, not application
/// state: every row is created by a join and destroyed when its connection goes away, the same
/// lifetime as <c>Hub&lt;T&gt;.Items</c>, and it holds nothing durable (a token and connection ids)
/// that could not be rebuilt from the clients themselves. The server runs as a single node today.
/// A horizontal deployment must route both peers of a session to one node, or move this map behind
/// a backplane, because a relay invocation has to reach the peer's connection.
/// </summary>
public sealed class WebRtcSessionRegistry
{
  public const int MaxParticipants = 2;
  public const int MaxSessions = 1_000;
  public const int MaxSessionsPerUser = 10;

  private const int TokenByteLength = 16;

  private readonly Dictionary<string, HashSet<string>> _connectionsToSessions = new(StringComparer.Ordinal);
  private readonly object _gate = new();
  private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
  private readonly Dictionary<string, HashSet<string>> _usersToSessions = new(StringComparer.Ordinal);

  /// <summary>
  /// The other participant's connection id, or null when the caller is not in the session or the
  /// session has no peer to relay to.
  /// </summary>
  public string? TryGetPeerConnectionId(string sessionId, string connectionId)
  {
    lock (_gate)
    {
      if (!_sessions.TryGetValue(sessionId, out var session) ||
          !session.Participants.ContainsKey(connectionId))
      {
        return null;
      }

      return session.Participants.Keys.FirstOrDefault(id => id != connectionId);
    }
  }

  /// <summary>
  /// Adds the connection to the session, creating the session when it is the first participant.
  /// A later participant must present the token the existing one received. Rejoining with a
  /// connection that is already a participant returns that participant's original token.
  /// </summary>
  public JoinResult TryJoin(
    string sessionId,
    string connectionId,
    string userKey,
    string? presentedToken)
  {
    lock (_gate)
    {
      if (_sessions.TryGetValue(sessionId, out var session))
      {
        if (session.Participants.TryGetValue(connectionId, out var existing))
        {
          return new JoinResult(existing.Token, null, OperationFailureCode.Unknown);
        }

        if (session.Participants.Count >= MaxParticipants)
        {
          return new JoinResult(
            null,
            "The session already has two participants.",
            OperationFailureCode.AlreadyExists);
        }

        if (session.Participants.Count == 1 &&
            !TokensMatch(session.Participants.Values.First().Token, presentedToken))
        {
          return new JoinResult(
            null,
            "The session token is invalid.",
            OperationFailureCode.PermissionDenied);
        }
      }
      else if (_sessions.Count >= MaxSessions)
      {
        return new JoinResult(
          null,
          "The server is at its session limit.",
          OperationFailureCode.Unknown);
      }

      var userSessions = GetUserSessions(userKey);
      if (userSessions.Count >= MaxSessionsPerUser)
      {
        return new JoinResult(
          null,
          "The user is at its session limit.",
          OperationFailureCode.Unknown);
      }

      if (session is null)
      {
        session = new Session(sessionId);
        _sessions[sessionId] = session;
      }

      var token = GenerateToken();
      _ = session.Participants.TryAdd(connectionId, new Participant(token, userKey));
      if (!_connectionsToSessions.TryGetValue(connectionId, out var sessionsForConnection))
      {
        sessionsForConnection = [];
        _connectionsToSessions[connectionId] = sessionsForConnection;
      }

      _ = sessionsForConnection.Add(sessionId);
      _ = userSessions.Add(sessionId);
      return new JoinResult(token, null, OperationFailureCode.Unknown);
    }
  }

  /// <summary>
  /// Removes one participant. Returns the surviving peer and its token, when one remains, so the
  /// peer can pass the token to whoever should take the departed slot.
  /// </summary>
  public LeaveNote? TryLeave(string sessionId, string connectionId)
  {
    lock (_gate)
    {
      if (!_sessions.TryGetValue(sessionId, out var session) ||
          !session.Participants.ContainsKey(connectionId))
      {
        return null;
      }

      RemoveParticipant(session, connectionId);
      return RemainingPeerNote(session);
    }
  }

  /// <summary>
  /// Removes a connection from every session it had joined. Returns one note per session that kept
  /// running, so each remaining peer learns its peer left.
  /// </summary>
  public IReadOnlyList<LeaveNote> TryLeaveAll(string connectionId)
  {
    lock (_gate)
    {
      if (!_connectionsToSessions.TryGetValue(connectionId, out var sessionsForConnection))
      {
        return [];
      }

      List<LeaveNote> notes = [];
      foreach (var sessionId in sessionsForConnection.ToArray())
      {
        if (!_sessions.TryGetValue(sessionId, out var session))
        {
          continue;
        }

        RemoveParticipant(session, connectionId);
        var note = RemainingPeerNote(session);
        if (note is not null)
        {
          notes.Add(note);
        }
      }

      return notes;
    }
  }

  private static string GenerateToken()
  {
    return Convert.ToHexString(RandomNumberGenerator.GetBytes(TokenByteLength)).ToLowerInvariant();
  }

  private static bool TokensMatch(string issuedToken, string? presentedToken)
  {
    // Attacker-controlled, so the length is checked against the fixed issued length before any
    // allocation.
    if (string.IsNullOrEmpty(presentedToken) || presentedToken.Length != issuedToken.Length)
    {
      return false;
    }

    return CryptographicOperations.FixedTimeEquals(
      Encoding.UTF8.GetBytes(issuedToken),
      Encoding.UTF8.GetBytes(presentedToken.ToLowerInvariant()));
  }

  private HashSet<string> GetUserSessions(string userKey)
  {
    if (!_usersToSessions.TryGetValue(userKey, out var userSessions))
    {
      userSessions = [];
      _usersToSessions[userKey] = userSessions;
    }

    return userSessions;
  }

  private LeaveNote? RemainingPeerNote(Session session)
  {
    if (session.Participants.Count == 0)
    {
      return null;
    }

    var peer = session.Participants.First();
    return new LeaveNote(session.SessionId, peer.Key, peer.Value.Token);
  }

  private void RemoveParticipant(Session session, string connectionId)
  {
    if (session.Participants.TryGetValue(connectionId, out var participant))
    {
      _ = session.Participants.Remove(connectionId);
      if (_usersToSessions.TryGetValue(participant.UserKey, out var userSessions))
      {
        _ = userSessions.Remove(session.SessionId);
        if (userSessions.Count == 0)
        {
          _ = _usersToSessions.Remove(participant.UserKey);
        }
      }
    }

    if (_connectionsToSessions.TryGetValue(connectionId, out var sessionsForConnection))
    {
      _ = sessionsForConnection.Remove(session.SessionId);
      if (sessionsForConnection.Count == 0)
      {
        _ = _connectionsToSessions.Remove(connectionId);
      }
    }

    if (session.Participants.Count == 0)
    {
      _ = _sessions.Remove(session.SessionId);
    }
  }

  public sealed record JoinResult(
    string? ConnectionToken,
    string? FailureReason,
    OperationFailureCode FailureCode);

  public sealed record LeaveNote(string SessionId, string? PeerConnectionId, string? SurvivorToken);

  private sealed record Participant(string Token, string UserKey);

  private sealed class Session(string sessionId)
  {
    public Dictionary<string, Participant> Participants { get; } = new(StringComparer.Ordinal);
    public string SessionId { get; } = sessionId;
  }
}
```


The hub:

**`ControlR.Web.Server/Hubs/WebRtcSessionHub.cs`**

```csharp
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Services.WebRtc;

namespace ControlR.Web.Server.Hubs;

/// <summary>
/// Session-scoped SDP and trickle-ICE relay between exactly two signed-in peers. The relay reads
/// only enough to refuse oversized or misshapen payloads; it never needs to understand a
/// description. Each relay call addresses the caller's one peer, so a connection that guessed the
/// session id can neither read nor siphon another pair's exchange. It can still claim an unclaimed
/// id, so ids that stand for a real pairing must be unguessable.
/// </summary>
[Authorize]
public class WebRtcSessionHub(WebRtcSessionRegistry sessionRegistry, ILogger<WebRtcSessionHub> logger)
  : HubWithItems<IWebRtcSessionHubClient>, IWebRtcSessionHub
{
  public const int MaxCandidateLength = 512;
  public const int MaxSdpLength = 8_192;
  public const int MaxSessionIdLength = 128;

  private readonly ILogger<WebRtcSessionHub> _logger = logger;
  private readonly WebRtcSessionRegistry _sessionRegistry = sessionRegistry;

  public Task<HubResult<string>> JoinWebRtcSession(JoinWebRtcSessionRequestDto request)
  {
    if (IsInvalidSessionId(request.SessionId))
    {
      return Task.FromResult(
        HubResult.Fail<string>("The session id is invalid.", OperationFailureCode.InvalidInput));
    }

    // The session key must survive reconnects, so it comes from the durable principal claims that
    // every accepted scheme stamps. The per-user cap is only as strong as this key.
    if (Context.User?.ToPrincipalDescriptor() is not { } principal)
    {
      return Task.FromResult(
        HubResult.Fail<string>(
          "The caller's identity is not usable.",
          OperationFailureCode.PermissionDenied));
    }

    var joined = _sessionRegistry.TryJoin(
      request.SessionId,
      Context.ConnectionId,
      $"{principal.PrincipalType}:{principal.PrincipalId}",
      request.Token);

    return Task.FromResult(
      joined.ConnectionToken is { } token
        ? HubResult.Ok(token)
        : HubResult.Fail<string>(
            joined.FailureReason ?? "The session could not be joined.",
            joined.FailureCode));
  }

  public Task<HubResult> LeaveWebRtcSession(LeaveWebRtcSessionRequestDto request)
  {
    if (IsInvalidSessionId(request.SessionId))
    {
      return Task.FromResult(
        HubResult.Fail("The session id is invalid.", OperationFailureCode.InvalidInput));
    }

    var left = _sessionRegistry.TryLeave(request.SessionId, Context.ConnectionId);

    // Ok even when the caller was not a participant: the caller's goal is to be out of the
    // session, and it is.
    return left?.PeerConnectionId is { } peerConnectionId
      ? NotifyPeerGone(left.SessionId, peerConnectionId, left.SurvivorToken)
      : Task.FromResult(HubResult.Ok());
  }

  public override async Task OnDisconnectedAsync(Exception? exception)
  {
    try
    {
      // One peer whose client vanished mid-invocation must not strand the notifications for the
      // other sessions this connection held.
      foreach (var left in _sessionRegistry.TryLeaveAll(Context.ConnectionId))
      {
        if (left.PeerConnectionId is not { } peerConnectionId)
        {
          continue;
        }

        try
        {
          await Clients.Client(peerConnectionId)
            .PeerGone(new WebRtcPeerGoneDto(left.SessionId, left.SurvivorToken));
        }
        catch (Exception ex)
        {
          _logger.LogWarning(
            ex,
            "Could not tell peer {PeerConnectionId} that its peer left WebRTC session {SessionId}.",
            peerConnectionId,
            left.SessionId);
        }
      }
    }
    finally
    {
      await base.OnDisconnectedAsync(exception);
    }
  }

  public async Task<HubResult> SendIceCandidate(WebRtcIceCandidateMessageDto message)
  {
    if (IsInvalidSessionId(message.SessionId))
    {
      return HubResult.Fail("The session id is invalid.", OperationFailureCode.InvalidInput);
    }

    // A null candidate carries end-of-candidates. A blank string is not that.
    if (message.Candidate is not null &&
        (string.IsNullOrWhiteSpace(message.Candidate) || message.Candidate.Length > MaxCandidateLength))
    {
      return HubResult.Fail("The candidate is invalid.", OperationFailureCode.InvalidInput);
    }

    var peerConnectionId = _sessionRegistry.TryGetPeerConnectionId(
      message.SessionId,
      Context.ConnectionId);
    if (peerConnectionId is null)
    {
      return HubResult.Fail(
        "The caller has no peer in that session.",
        OperationFailureCode.NotFound);
    }

    await Clients.Client(peerConnectionId).ReceiveIceCandidate(message);
    return HubResult.Ok();
  }

  public async Task<HubResult> SendSdpAnswer(WebRtcSdpMessageDto message)
  {
    return await SendSdp(
      message,
      "answer",
      (client, payload) => client.ReceiveSdpAnswer(payload));
  }

  public async Task<HubResult> SendSdpOffer(WebRtcSdpMessageDto message)
  {
    return await SendSdp(
      message,
      "offer",
      (client, payload) => client.ReceiveSdpOffer(payload));
  }

  private static bool IsInvalidSessionId(string? sessionId)
  {
    return string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > MaxSessionIdLength;
  }

  private async Task<HubResult> NotifyPeerGone(
    string sessionId,
    string peerConnectionId,
    string? survivorToken)
  {
    await Clients.Client(peerConnectionId).PeerGone(new WebRtcPeerGoneDto(sessionId, survivorToken));
    return HubResult.Ok();
  }

  private async Task<HubResult> SendSdp(
    WebRtcSdpMessageDto message,
    string expectedType,
    Func<IWebRtcSessionHubClient, WebRtcSdpMessageDto, Task> deliver)
  {
    if (IsInvalidSessionId(message.SessionId))
    {
      return HubResult.Fail("The session id is invalid.", OperationFailureCode.InvalidInput);
    }

    if (!string.Equals(message.Type, expectedType, StringComparison.OrdinalIgnoreCase))
    {
      return HubResult.Fail(
        $"The description type must be {expectedType}.",
        OperationFailureCode.InvalidInput);
    }

    if (string.IsNullOrEmpty(message.Sdp) || message.Sdp.Length > MaxSdpLength)
    {
      return HubResult.Fail("The description is invalid.", OperationFailureCode.InvalidInput);
    }

    var peerConnectionId = _sessionRegistry.TryGetPeerConnectionId(
      message.SessionId,
      Context.ConnectionId);
    if (peerConnectionId is null)
    {
      return HubResult.Fail(
        "The caller has no peer in that session.",
        OperationFailureCode.NotFound);
    }

    await deliver(Clients.Client(peerConnectionId), message);
    return HubResult.Ok();
  }
}
```


The rate-limit policy:

**`ControlR.Web.Server/RateLimiting/IceServersRateLimitPolicy.cs`**

```csharp
using System.Security.Claims;
using System.Threading.RateLimiting;

namespace ControlR.Web.Server.RateLimiting;

/// <summary>
/// Bounds ice-server fetches per authenticated principal. Each call can mint a paid Cloudflare
/// TURN credential, so the partition follows the identity rather than the route.
/// </summary>
public static class IceServersRateLimitPolicy
{
  public const string PolicyName = nameof(IceServersRateLimitPolicy);

  public static Func<HttpContext, RateLimitPartition<string>> Create()
  {
    return httpContext =>
    {
      var principal = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? httpContext.Connection.RemoteIpAddress?.ToString()
        ?? "unknown";

      return RateLimitPartition.GetFixedWindowLimiter(
        principal,
        _ => new FixedWindowRateLimiterOptions
        {
          PermitLimit = 30,
          Window = TimeSpan.FromMinutes(1),
          QueueLimit = 0,
          AutoReplenishment = true
        });
    };
  }
}
```


The endpoint:

**`ControlR.Web.Server/Api/V1/IceServersController.cs`**

```csharp
using Asp.Versioning;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.IceServers;
using ControlR.Web.Server.Services.WebRtc;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControlR.Web.Server.Api.V1;

/// <summary>
/// ICE servers for a WebRTC session. TURN credentials are minted per call and expire on their
/// own, so the response is served no-store and the route is rate-limited per principal.
/// </summary>
[Route(HttpConstants.V1.IceServersEndpoint)]
[ApiController]
[Authorize]
[ApiVersion(ApiVersions.V1)]
public class IceServersController(
  IIceServerProvider iceServerProvider) : ControllerBase
{
  private readonly IIceServerProvider _iceServerProvider = iceServerProvider;

  [HttpGet]
  [EnableRateLimiting(IceServersRateLimitPolicy.PolicyName)]
  [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
  [ProducesResponseType<IceServersResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  public async Task<ActionResult<IceServersResponseDto>> Get(CancellationToken cancellationToken)
  {
    var servers = await _iceServerProvider.GetIceServers(cancellationToken);
    return new IceServersResponseDto([
      .. servers.Select(server => new IceServerDto(server.Urls, server.Username, server.Credential)),
    ]);
  }
}
```


Registration lives in `Startup/WebApplicationBuilderExtensions.cs`, inside `AddControlrServer`. Two usings go at the top of the file:

```csharp
using ControlR.Web.Server.Services.WebRtc;
using ControlR.WebRtc.Turn;
```

Options binding and the startup guard go beside the other `Configure` calls:

```csharp
builder.Services.Configure<WebRtcOptions>(
  builder.Configuration.GetSection(WebRtcOptions.SectionKey));

// Out-of-range mint lifetimes would silently degrade every credential fetch to the static
// servers, so the misconfiguration fails here instead, at startup. Only a configured secret
// consumes the value, and the window is wider than the mint's 1 s protocol floor: a client
// on a real network must finish ICE gathering and the Allocate round trip inside the
// credential's life.
var webRtcOptions = builder.Configuration
  .GetSection(WebRtcOptions.SectionKey)
  .Get<WebRtcOptions>() ?? new WebRtcOptions();

if (!string.IsNullOrWhiteSpace(webRtcOptions.TurnSecret)
    && (webRtcOptions.TurnCredentialLifetime < WebRtcOptions.MinConfiguredCredentialLifetime
        || webRtcOptions.TurnCredentialLifetime > TurnLongTermCredentials.MaxLifetime))
{
  throw new InvalidOperationException(
      $"WebRtc:TurnCredentialLifetime must be between {WebRtcOptions.MinConfiguredCredentialLifetime} and {TurnLongTermCredentials.MaxLifetime} when WebRtc:TurnSecret is set.");
}
```

The rate-limit policy goes beside the other `AddPolicy` calls:

```csharp
options.AddPolicy(
  IceServersRateLimitPolicy.PolicyName,
  IceServersRateLimitPolicy.Create());
```

The services go beside the other registrations:

```csharp
builder.Services.AddHttpClient<ICloudflareTurnApi, CloudflareTurnApi>(client =>
{
  client.BaseAddress = new Uri(CloudflareTurnApi.BaseUrl);
});
builder.Services.AddScoped<IIceServerProvider, IceServerProvider>();
builder.Services.AddSingleton<WebRtcSessionRegistry>();
```

The hub route goes in `Program.cs`, beside the `ViewerHub` and `AssistHub` routes:

```csharp
app.MapHub<WebRtcSessionHub>(AppConstants.WebRtcSessionHubPath);
```

Configuration goes in `appsettings.json`:

```json
"WebRtc": {
  "CloudflareTurnApiToken": null,
  "CloudflareTurnKeyId": null,
  "CloudflareTurnTtl": "24:00:00",
  "IceServers": [],
  "TurnCredentialLifetime": "00:30:00",
  "TurnHost": null,
  "TurnPort": 3478,
  "TurnSecret": null,
  "TurnUsername": "controlr"
}
```

Each `IceServers` entry takes `Urls`, `Username`, and `Credential`, as `StaticIceServerOptions` shows.

`ControlR.Web.Server_v1.json` is generated from the controllers. Regenerate it after adding `IceServersController`.

### 3. Web client

`ControlR.Web.Client` turns the hub's callbacks into messenger messages that components subscribe to:

**`ControlR.Web.Client/Services/WebRtcSessionHubClient.cs`**

```csharp
using ControlR.Libraries.Api.Contracts.Hubs.Clients;

namespace ControlR.Web.Client.Services;

public class WebRtcSessionHubClient(IMessenger messenger) : IWebRtcSessionHubClient
{
  private readonly IMessenger _messenger = messenger;

  public Task PeerGone(WebRtcPeerGoneDto dto) =>
    _messenger.Send(new DtoReceivedMessage<WebRtcPeerGoneDto>(dto));

  public Task ReceiveIceCandidate(WebRtcIceCandidateMessageDto message) =>
    _messenger.Send(new DtoReceivedMessage<WebRtcIceCandidateMessageDto>(message));

  // Both events would otherwise land as the same DtoReceivedMessage<WebRtcSdpMessageDto>. The hub
  // accepted only a case-insensitive match to the method name, so the channel decides the kind and
  // the case is normalized here for ordinal comparison by subscribers.
  public Task ReceiveSdpAnswer(WebRtcSdpMessageDto message) =>
    _messenger.Send(new DtoReceivedMessage<WebRtcSdpMessageDto>(message with { Type = "answer" }));

  public Task ReceiveSdpOffer(WebRtcSdpMessageDto message) =>
    _messenger.Send(new DtoReceivedMessage<WebRtcSdpMessageDto>(message with { Type = "offer" }));
}
```


Registration goes in `Startup/IServiceCollectionExtensions.cs`, beside the other hub clients:

```csharp
services.AddStronglyTypedSignalrClient<IWebRtcSessionHub, IWebRtcSessionHubClient, WebRtcSessionHubClient>(ServiceLifetime.Scoped);
```

A peer builds its connection configuration from the ICE servers endpoint. Each `IceServerDto` maps to `new RTCIceServer(dto.Urls, dto.Username, dto.Credential)`, and the list goes in `RTCConfiguration.IceServers`.

### 4. API client

`ControlR.ApiClient` gains one endpoint group:

**`ControlR.ApiClient/Interfaces/V1/IIceServersApi.cs`**

```csharp
using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.IceServers;

namespace ControlR.ApiClient.Interfaces.V1;

public interface IIceServersApi
{
  [ApiRoute($"{HttpConstants.V1.IceServersEndpoint}", "GET")]
  Task<ApiResult<IceServersResponseDto>> GetIceServers(CancellationToken cancellationToken = default);
}
```


**`ControlR.ApiClient/Implementations/V1Api.IceServers.cs`**

```csharp
using System.Net.Http.Json;
using ControlR.ApiClient.Interfaces.V1;
using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.IceServers;

namespace ControlR.ApiClient;

internal partial class V1Api
{
  async Task<ApiResult<IceServersResponseDto>> IIceServersApi.GetIceServers(CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
      await _client.HttpClient.GetFromJsonAsync<IceServersResponseDto>(
        HttpConstants.V1.IceServersEndpoint,
        cancellationToken));
  }
}
```


Two additions wire it into the existing API surface:

```csharp
// Interfaces/V1/IControlrV1Api.cs
IIceServersApi IceServers { get; }

// Implementations/V1Api.cs, with IIceServersApi added to the interface list
public IIceServersApi IceServers => this;
```

### 5. Tests

The branch carries five test classes for this wiring. They are not reproduced here.

- `Tests/ControlR.Web.Server.Tests/WebRtcSessionHubTests.cs` covers join admission, the token rules, per-user session limits, payload limits, and relay to the peer only.
- `Tests/ControlR.Web.Server.Tests/WebRtcLifetimeGuardTests.cs` covers the startup guard on `TurnCredentialLifetime`.
- `Tests/ControlR.Web.Server.Tests/V1/IceServersV1ControllerTests.cs` covers the provider chain, its fallbacks, and the anonymous 401.
- `Tests/ControlR.Web.Server.Tests/V1/CloudflareTurnApiTests.cs` covers the Cloudflare request shape, the TTL clamp, and error handling.
- `Tests/ControlR.Web.Client.Tests/WebRtcSessionHubClientTests.cs` covers the offer and answer type normalization.

## Invariants to keep when adapting the code

- The TURN host comes from configuration or the public base URL, never from the request's `Host` header. A forged header would aim every client at an attacker's relay.
- `GET /api/v1/ice-servers` is rate-limited per principal and served `no-store`. Each call can mint a paid Cloudflare credential.
- A session holds two participants. A user holds at most ten sessions, and the server at most 1,000.
- A token belongs to a participant, not to a session, and is compared in fixed time.
- An SDP body is at most 8,192 characters and a candidate at most 512. The hub never interprets either.
- Startup fails when `TurnSecret` is set and `TurnCredentialLifetime` is outside one minute to the mint's maximum.

## Types the wiring uses

Check these when the server or client has moved since the code was parked:

- `HubWithItems<T>` in `ControlR.Web.Server/Hubs/HubWithItems.cs`, the hub base class.
- `ToPrincipalDescriptor()` in `ControlR.Web.Server/Authz/Permissions/ClaimsPrincipalExtensions.cs`, which reads the caller's durable identity claims.
- `IPublicUrlProvider` in `ControlR.Web.Server/Services/PublicUrlProvider.cs`, the trusted source for the TURN host.
- `HubResult` and `OperationFailureCode` in `ControlR.Libraries.Api.Contracts`.
- `AddStronglyTypedSignalrClient` in `ControlR.Libraries.Signalr.Client`.
- `IMessenger` from `CommunityToolkit.Mvvm` and `DtoReceivedMessage<T>` in `ControlR.Libraries.Messenger.Extensions`, which the hub client feeds.
- `TurnLongTermCredentials` and `TurnServerUrl` in `ControlR.WebRtc`, the credential mint.
