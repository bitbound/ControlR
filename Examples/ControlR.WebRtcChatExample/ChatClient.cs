using ControlR.WebRtc.DataChannels;
using ControlR.WebRtc.PeerConnection;
using ControlR.WebRtc.Signaling;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace ControlR.WebRtcChatExample;

// Signaling and mesh engine: one WebSocket to the server, one RTCPeerConnection and one open chat
// channel per peer. The joiner creates the offer toward every peer already in the room, so a pair
// never races for the initiator role. The offerer opens the channel once its connection reports
// Connected, because this stack creates channels only on a Connected connection. After the
// handshake the server carries nothing; chat bytes travel peer to peer over DataChannels.
public sealed class ChatClient : IAsyncDisposable
{
  private readonly RTCConfiguration? _configuration;
  private readonly string _displayName;
  private readonly Dictionary<string, PeerLink> _links = new(StringComparer.Ordinal);
  private readonly string _room;
  private readonly SemaphoreSlim _sendLock = new(1, 1);
  private readonly Uri _serverUri;
  private readonly CancellationTokenSource _shutdown = new();

  private string? _peerId;
  private ClientWebSocket? _socket;

  public ChatClient(
    Uri serverUri,
    string room,
    string displayName,
    RTCConfiguration? configuration = null)
  {
    _serverUri = serverUri;
    _room = room;
    _displayName = displayName;
    _configuration = configuration;
  }

  public event Action<string>? ActivityLogged;
  public event Action<string, string>? ChatMessageReceived;
  public event Action? PeersChanged;

  public string? PeerId => _peerId;
  public IReadOnlyList<ChatPeerInfo> Peers =>
    _links.Values
      .Select(link => new ChatPeerInfo(
        link.PeerId,
        link.Name,
        link.Channel?.ReadyState == RTCDataChannelState.Open))
      .ToList();

  public async Task Connect()
  {
    _socket = new ClientWebSocket();
    await _socket.ConnectAsync(_serverUri, _shutdown.Token);
    await SendEnvelope(new ChatEnvelope { Type = "join", Room = _room, Name = _displayName });
    _ = Task.Run(() => Receive());
  }

  public async ValueTask DisposeAsync()
  {
    _shutdown.Cancel();

    foreach (var link in _links.Values)
    {
      if (link.Connection is { } connection)
      {
        await connection.DisposeAsync();
      }
    }

    _socket?.Dispose();
    _sendLock.Dispose();
    _shutdown.Dispose();
  }

  public void Send(string text)
  {
    foreach (var link in _links.Values)
    {
      if (link.Channel is { ReadyState: RTCDataChannelState.Open } channel)
      {
        channel.Send(text);
      }
    }
  }

  private async Task ApplyCandidate(PeerLink link, RTCPeerConnection connection, RTCIceCandidate? candidate)
  {
    try
    {
      await connection.AddIceCandidateAsync(candidate);
      Log($"applied candidate to {link.Name}: {candidate?.Candidate ?? "(end of candidates)"}");
    }
    catch (ArgumentException ex)
    {
      // Chrome obfuscates LAN host candidates as mDNS .local names this stack cannot resolve, and
      // the facade refuses them at the door. Dropping keeps the loop alive; the pair still meets
      // on any usable candidate both sides were given.
      Log($"dropping candidate from {link.Name}: {ex.Message}");
    }
  }

  private RTCPeerConnection CreateConnection(PeerLink link)
  {
    var connection = new RTCPeerConnection(_configuration);
    link.Connection = connection;

    connection.ConnectionStateChange += state =>
    {
      Log($"{link.Name} is {state}.");
      if (state == RTCPeerConnectionState.Connected && link.IsOfferer && link.Channel is null)
      {
        _ = OpenOfferedChannel(link);
      }
    };
    connection.DataChannelReceived += channel => WireChannel(link, channel);
    connection.IceCandidateGenerated += candidate =>
    {
      Log($"gathered for {link.Name}: {candidate.Candidate}");
      _ = SignalSafely(link.PeerId, "candidate", candidate);
    };
    connection.IceGatheringCompleted += () => _ = SignalSafely(link.PeerId, "candidate", null);

    return connection;
  }

  private async Task FlushPendingCandidates(PeerLink link, RTCPeerConnection connection)
  {
    foreach (var candidate in link.PendingCandidates)
    {
      await ApplyCandidate(link, connection, candidate);
    }

    link.PendingCandidates.Clear();
  }

  private PeerLink GetOrCreateLink(string peerId)
  {
    if (!_links.TryGetValue(peerId, out var link))
    {
      link = new PeerLink(peerId) { Name = peerId };
      _links[peerId] = link;
    }

    return link;
  }

  private async Task Handle(ChatEnvelope? envelope)
  {
    switch (envelope?.Type)
    {
      case "welcome":
        _peerId = envelope.PeerId;
        Log($"joined as {envelope.PeerId}.");
        foreach (var peer in envelope.Peers ?? [])
        {
          await OfferTo(peer);
        }

        break;

      case "peer-joined":
        if (envelope.PeerId is { } joinedId)
        {
          GetOrCreateLink(joinedId).Name = envelope.Name ?? joinedId;
          Log($"{envelope.Name} joined.");
        }

        break;

      case "peer-left":
        if (envelope.PeerId is { } leftId && _links.Remove(leftId))
        {
          Log($"{leftId} left.");
          PeersChanged?.Invoke();
        }

        break;

      case "signal":
        await HandleSignal(envelope);
        break;
    }
  }

  private async Task HandleAnswer(string from, JsonElement? payload)
  {
    var description = payload?.Deserialize<RTCSessionDescription>(ChatJson.Options);
    if (description is null)
    {
      Log($"answer from {from} was missing its description.");
      return;
    }

    if (_links.TryGetValue(from, out var link) && link.Connection is { } connection)
    {
      await connection.SetRemoteDescriptionAsync(description);
    }
  }

  private async Task HandleCandidate(string from, JsonElement? payload)
  {
    var link = GetOrCreateLink(from);
    var candidate = payload?.Deserialize<RTCIceCandidate>(ChatJson.Options);

    // Candidates may reach us before the offer that creates the connection: gathering starts at
    // CreateOfferAsync, so a peer can signal them ahead of its offer.
    if (link.Connection is not { } connection)
    {
      link.PendingCandidates.Add(candidate);
      return;
    }

    await ApplyCandidate(link, connection, candidate);
  }

  private async Task HandleOffer(string from, JsonElement? payload)
  {
    var description = payload?.Deserialize<RTCSessionDescription>(ChatJson.Options);
    if (description is null)
    {
      Log($"offer from {from} was missing its description.");
      return;
    }

    var link = GetOrCreateLink(from);
    var connection = link.Connection ?? CreateConnection(link);
    await connection.SetRemoteDescriptionAsync(description);

    var answer = await connection.CreateAnswerAsync();

    await connection.SetLocalDescriptionAsync(answer);
    await FlushPendingCandidates(link, connection);
    await Signal(from, "answer", answer);
    PeersChanged?.Invoke();
  }

  private async Task HandleSignal(ChatEnvelope envelope)
  {
    if (envelope.To != _peerId || envelope.From is not { } from)
    {
      return;
    }

    try
    {
      switch (envelope.Kind)
      {
        case "offer":
          await HandleOffer(from, envelope.Payload);
          break;

        case "answer":
          await HandleAnswer(from, envelope.Payload);
          break;

        case "candidate":
          await HandleCandidate(from, envelope.Payload);
          break;
      }
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // One peer's bad payload must not take the receive loop, and with it every other session.
      Log($"could not process {envelope.Kind} from {from}: {ex.Message}");
    }
  }

  private void Log(string message)
  {
    ActivityLogged?.Invoke($"{DateTime.Now:HH:mm:ss} {message}");
  }

  private async Task OfferTo(PeerInfo peer)
  {
    var link = GetOrCreateLink(peer.PeerId);
    link.Name = peer.Name;
    link.IsOfferer = true;
    var connection = CreateConnection(link);

    var offer = await connection.CreateOfferAsync();

    await connection.SetLocalDescriptionAsync(offer);
    await Signal(peer.PeerId, "offer", offer);
    PeersChanged?.Invoke();
  }

  private async Task OpenOfferedChannel(PeerLink link)
  {
    try
    {
      if (link.Connection is not { } connection || link.Channel is not null)
      {
        return;
      }

      var channel = await connection.CreateDataChannelAsync($"chat-{_peerId}-{link.PeerId}");

      WireChannel(link, channel);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      Log($"could not open the channel to {link.Name}: {ex.Message}");
    }
  }

  private async Task Receive()
  {
    var buffer = new byte[64 * 1024];

    try
    {
      while (_socket is { State: WebSocketState.Open } socket && !_shutdown.IsCancellationRequested)
      {
        StringBuilder text = new();
        WebSocketReceiveResult result;
        do
        {
          result = await socket.ReceiveAsync(buffer, _shutdown.Token);
          if (result.MessageType == WebSocketMessageType.Close)
          {
            return;
          }

          _ = text.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
        }
        while (!result.EndOfMessage);

        await Handle(JsonSerializer.Deserialize<ChatEnvelope>(text.ToString(), ChatJson.Options));
      }
    }
    catch (OperationCanceledException)
    {
    }
    catch (Exception ex)
    {
      Log($"receive loop failed: {ex}");
    }
  }

  private async Task SendEnvelope(ChatEnvelope envelope)
  {
    if (_socket is not { State: WebSocketState.Open } socket)
    {
      return;
    }

    var json = JsonSerializer.Serialize(envelope, ChatJson.Options);
    await _sendLock.WaitAsync(_shutdown.Token);

    try
    {
      await socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, _shutdown.Token);
    }
    finally
    {
      _sendLock.Release();
    }
  }

  private async Task Signal(string to, string kind, object? payload)
  {
    if (_peerId is null)
    {
      return;
    }

    await SendEnvelope(
      new ChatEnvelope
      {
        Type = "signal",
        From = _peerId,
        To = to,
        Kind = kind,
        Payload = payload is null ? null : JsonSerializer.SerializeToElement(payload, ChatJson.Options)
      });
  }

  private async Task SignalSafely(string to, string kind, object? payload)
  {
    try
    {
      await Signal(to, kind, payload);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      Log($"could not send {kind} to {to}: {ex.Message}");
    }
  }

  private void WireChannel(PeerLink link, RTCDataChannel channel)
  {
    link.Channel = channel;
    channel.MessageReceived += message => ChatMessageReceived?.Invoke(link.Name, Encoding.UTF8.GetString(message.Data.Span));
    channel.Opened += () => PeersChanged?.Invoke();
    channel.Closed += () => PeersChanged?.Invoke();
    PeersChanged?.Invoke();
  }

  private sealed class PeerLink(string peerId)
  {
    public RTCDataChannel? Channel { get; set; }
    public RTCPeerConnection? Connection { get; set; }
    public bool IsOfferer { get; set; }
    public string Name { get; set; } = peerId;
    public string PeerId { get; } = peerId;
    public List<RTCIceCandidate?> PendingCandidates { get; } = [];
  }
}
