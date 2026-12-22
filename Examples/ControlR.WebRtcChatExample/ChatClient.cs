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
// handshake the server carries nothing. Chat bytes travel peer to peer over DataChannels.
public sealed class ChatClient : IAsyncDisposable
{
  private readonly RTCConfiguration? _configuration;
  private readonly string _displayName;
  private readonly object _gate = new();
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
  public event Action<string>? DebugLogged;
  public event Action<string, string>? ChatMessageReceived;
  public event Action? PeersChanged;

  public string? PeerId => _peerId;
  public IReadOnlyList<ChatPeerInfo> Peers
  {
    get
    {
      lock (_gate)
      {
        return _links.Values
          .Select(link => new ChatPeerInfo(
            link.PeerId,
            link.Name,
            link.Channel?.ReadyState == RTCDataChannelState.Open))
          .ToList();
      }
    }
  }

  public async Task Connect()
  {
    Debug($"ws connecting to {_serverUri}.");
    _socket = new ClientWebSocket();
    await _socket.ConnectAsync(_serverUri, _shutdown.Token);
    Debug("ws open.");
    await SendEnvelope(new ChatEnvelope { Type = "join", Room = _room, Name = _displayName });
    _ = Task.Run(() => Receive());
  }

  public async ValueTask DisposeAsync()
  {
    _shutdown.Cancel();
    List<PeerLink> links;
    lock (_gate)
    {
      links = [.. _links.Values];
      _links.Clear();
    }

    try
    {
      foreach (var link in links)
      {
        await DisposeConnection(link.Connection);
      }
    }
    finally
    {
      _socket?.Dispose();
      _sendLock.Dispose();
      _shutdown.Dispose();
    }
  }

  public void Send(string text)
  {
    List<RTCDataChannel> channels;
    lock (_gate)
    {
      channels = _links.Values
        .Select(link => link.Channel)
        .Where(channel => channel?.ReadyState == RTCDataChannelState.Open)
        .Cast<RTCDataChannel>()
        .ToList();
    }

    foreach (var channel in channels)
    {
      try
      {
        channel.Send(text);
      }
      catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
      {
        // The channel can leave Open between the snapshot and the write, and an oversized paste
        // exceeds the message cap. One closed peer must not fail the broadcast or fault the caller.
        Log($"dropped a message: {ex.Message}");
        Debug($"dc tx dropped: {ex.Message}");
      }
    }
  }

  private async Task ApplyCandidate(PeerLink link, RTCPeerConnection connection, RTCIceCandidate? candidate)
  {
    try
    {
      await connection.AddIceCandidateAsync(candidate);
      Log($"applied candidate to {link.Name}: {candidate?.Candidate ?? "(end of candidates)"}");
      Debug($"dc {link.Name}: candidate applied ({candidate?.Candidate ?? "end of candidates"}).");
    }
    catch (ArgumentException ex)
    {
      // Chrome obfuscates LAN host candidates as mDNS .local names this stack cannot resolve, and
      // the facade refuses them at the door. Dropping keeps the loop alive. The pair still meets
      // on any usable candidate both sides were given.
      Log($"dropping candidate from {link.Name}: {ex.Message}");
      Debug($"dc {link.Name}: candidate refused: {ex.Message}");
    }
  }

  private RTCPeerConnection CreateConnection(PeerLink link)
  {
    var connection = new RTCPeerConnection(_configuration);
    link.Connection = connection;

    connection.ConnectionStateChange += state =>
    {
      Log($"{link.Name} is {state}.");
      Debug($"pc {link.Name}: connection state {state}.");
      if (state == RTCPeerConnectionState.Connected && link.IsOfferer && !link.ChannelOpened)
      {
        _ = OpenOfferedChannel(link);
      }
      else if (state == RTCPeerConnectionState.Failed)
      {
        // A peer that stays attached to the server but cannot reach the data plane would pin a
        // dead connection, its agent, and its pending candidates until the room breaks up.
        _ = RetireLink(link, $"{link.Name} failed to connect.");
      }
    };
    connection.DataChannelReceived += channel =>
    {
      Debug($"dc {link.Name}: peer opened channel \"{channel.Label}\" (id {channel.Id}).");
      WireChannel(link, channel);
    };
    connection.IceCandidateGenerated += candidate =>
    {
      Log($"gathered for {link.Name}: {candidate.Candidate}");
      Debug($"pc {link.Name}: gathered {candidate.Candidate}");
      _ = SignalSafely(link.PeerId, "candidate", candidate);
    };
    connection.IceGatheringCompleted += () =>
    {
      Debug($"pc {link.Name}: gathering complete.");
      _ = SignalSafely(link.PeerId, "candidate", null);
    };

    return connection;
  }

  private void Debug(string message)
  {
    DebugLogged?.Invoke($"{DateTime.Now:HH:mm:ss.fff} {message}");
  }

  private async Task DisposeConnection(RTCPeerConnection? connection)
  {
    if (connection is null)
    {
      return;
    }

    try
    {
      await connection.DisposeAsync();
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // Teardown of one peer never gates the others.
    }
  }

  private async Task FlushPendingCandidates(PeerLink link, RTCPeerConnection connection)
  {
    if (link.PendingCandidates.Count > 0)
    {
      Debug($"pc {link.Name}: flushing {link.PendingCandidates.Count} buffered candidates.");
    }

    foreach (var candidate in link.PendingCandidates)
    {
      await ApplyCandidate(link, connection, candidate);
    }

    link.PendingCandidates.Clear();
  }

  private PeerLink? GetLink(string peerId)
  {
    lock (_gate)
    {
      return _links.TryGetValue(peerId, out var link) ? link : null;
    }
  }

  private PeerLink GetOrCreateLink(string peerId)
  {
    lock (_gate)
    {
      if (!_links.TryGetValue(peerId, out var link))
      {
        link = new PeerLink(peerId) { Name = peerId };
        _links[peerId] = link;
      }

      return link;
    }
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
          lock (_gate)
          {
            GetOrCreateLink(joinedId).Name = envelope.Name ?? joinedId;
          }

          Log($"{envelope.Name} joined.");
        }

        break;

      case "peer-left":
        if (envelope.PeerId is { } leftId)
        {
          _ = RetireLink(GetLink(leftId), $"{leftId} left.");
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

    if (GetLink(from)?.Connection is { } connection)
    {
      await connection.SetRemoteDescriptionAsync(description);
    }
  }

  private async Task HandleCandidate(string from, JsonElement? payload)
  {
    var link = GetLink(from);
    if (link is null)
    {
      // The server relays only between peers it has welcomed, so an unknown id is a stale or
      // forged signal. Creating a link here would let it linger as a phantom participant.
      Log($"dropping a candidate from unknown peer {from}.");
      return;
    }

    var candidate = payload?.Deserialize<RTCIceCandidate>(ChatJson.Options);

    // A peer's candidates ride separate relay hops from its offer, so they can arrive first.
    if (link.Connection is not { } connection)
    {
      Debug($"pc {link.Name}: buffering candidate, no connection yet ({link.PendingCandidates.Count + 1} held).");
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
      Debug($"ws {envelope.Kind} from {from} failed: {ex}");
    }
  }

  private void Log(string message)
  {
    ActivityLogged?.Invoke($"{DateTime.Now:HH:mm:ss} {message}");
  }

  private async Task OfferTo(PeerInfo peer)
  {
    var link = GetOrCreateLink(peer.PeerId);
    lock (_gate)
    {
      link.Name = peer.Name;
      link.IsOfferer = true;
    }

    if (link.Connection is { } stale)
    {
      // A re-join can race a peer-left. Replace the old connection rather than orphan it.
      _ = DisposeConnection(stale);
    }

    var connection = CreateConnection(link);

    var offer = await connection.CreateOfferAsync();

    await connection.SetLocalDescriptionAsync(offer);
    await Signal(peer.PeerId, "offer", offer);
    PeersChanged?.Invoke();
  }

  private async Task OpenOfferedChannel(PeerLink link)
  {
    lock (_gate)
    {
      if (link.ChannelOpened)
      {
        return;
      }

      link.ChannelOpened = true;
    }

    try
    {
      if (link.Connection is not { } connection)
      {
        return;
      }

      var channel = await connection.CreateDataChannelAsync($"chat-{_peerId}-{link.PeerId}");

      Debug($"dc {link.Name}: opened channel \"{channel.Label}\" (id {channel.Id}).");
      WireChannel(link, channel);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      lock (_gate)
      {
        link.ChannelOpened = false;
      }

      Log($"could not open the channel to {link.Name}: {ex.Message}");
      Debug($"dc {link.Name}: opening failed: {ex}");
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
        try
        {
          do
          {
            result = await socket.ReceiveAsync(buffer, _shutdown.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
              Debug("ws closed by the server.");
              return;
            }

            _ = text.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
          }
          while (!result.EndOfMessage);

          Debug($"ws rx {text.Length} bytes");
          await Handle(JsonSerializer.Deserialize<ChatEnvelope>(text.ToString(), ChatJson.Options));
        }
        catch (OperationCanceledException)
        {
          return;
        }
        catch (WebSocketException ex)
        {
          Debug($"ws failed: {ex.Message}");
          return;
        }
        catch (Exception ex)
        {
          // One malformed frame must not end signaling for every session.
          Log($"could not process a frame: {ex.Message}");
          Debug($"frame failed: {ex}");
        }
      }
    }
    catch (Exception ex)
    {
      Log($"receive loop failed: {ex}");
    }
  }

  private async Task RetireLink(PeerLink? link, string reason)
  {
    if (link is null)
    {
      return;
    }

    bool removed;
    lock (_gate)
    {
      removed = _links.Remove(link.PeerId);
    }

    if (!removed)
    {
      return;
    }

    Log(reason);
    await DisposeConnection(link.Connection);
    PeersChanged?.Invoke();
  }

  private async Task SendEnvelope(ChatEnvelope envelope)
  {
    if (_socket is not { State: WebSocketState.Open } socket)
    {
      return;
    }

    var json = JsonSerializer.Serialize(envelope, ChatJson.Options);
    Debug($"ws tx {envelope.Type}{(envelope.Kind is { } kind ? $"/{kind} to {envelope.To}" : string.Empty)} ({json.Length} bytes)");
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
      Debug($"ws signal {kind} to {to} failed: {ex}");
    }
  }

  private void WireChannel(PeerLink link, RTCDataChannel channel)
  {
    lock (_gate)
    {
      // The facade exposes no channel close; the owning connection disposes its channels, and a
      // replaced one stops being reachable from Send here.
      link.Channel = channel;
      link.ChannelOpened = true;
    }

    channel.MessageReceived += message =>
    {
      if (message.IsText)
      {
        Debug($"dc {link.Name}: rx text {message.Data.Length} bytes");
        ChatMessageReceived?.Invoke(link.Name, Encoding.UTF8.GetString(message.Data.Span));
      }
      else
      {
        Debug($"dc {link.Name}: rx binary {message.Data.Length} bytes, ignored");
      }
    };
    channel.Opened += () =>
    {
      Debug($"dc {link.Name}: channel \"{channel.Label}\" open (id {channel.Id}).");
      PeersChanged?.Invoke();
    };
    channel.Closed += () =>
    {
      Debug($"dc {link.Name}: channel \"{channel.Label}\" closed.");
      PeersChanged?.Invoke();
    };
    PeersChanged?.Invoke();
  }

  private sealed class PeerLink(string peerId)
  {
    public RTCDataChannel? Channel { get; set; }
    public bool ChannelOpened { get; set; }
    public RTCPeerConnection? Connection { get; set; }
    public bool IsOfferer { get; set; }
    public string Name { get; set; } = peerId;
    public string PeerId { get; } = peerId;
    public List<RTCIceCandidate?> PendingCandidates { get; } = [];
  }
}
