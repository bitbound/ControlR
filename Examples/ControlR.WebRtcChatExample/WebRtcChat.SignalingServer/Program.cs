using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace ControlR.WebRtcChatExample.SignalingServer;

// Room lobby and signaling relay for the WebRTC chat example. Peers exchange SDP and ICE through
// this server, then talk peer to peer. It is test plumbing, not production signaling: no auth, no
// TLS, no retransmits. It listens on loopback unless told otherwise and suits LAN testing.
public static class Program
{
  private static readonly object _gate = new();
  private static readonly Dictionary<string, Room> _rooms = new(StringComparer.OrdinalIgnoreCase);

  public static async Task Main(string[] args)
  {
    var builder = WebApplication.CreateBuilder(args);

    if (!args.Any(a => a.StartsWith("--urls", StringComparison.Ordinal)))
    {
      builder.WebHost.UseUrls("http://localhost:5199");
    }

    var app = builder.Build();
    app.UseWebSockets();
    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.Map("/ws", HandleConnection);
    await app.RunAsync();
  }

  private static ChatEnvelope? Deserialize(string? text)
  {
    return string.IsNullOrWhiteSpace(text) ? null : JsonSerializer.Deserialize<ChatEnvelope>(text, ChatJson.Options);
  }

  private static async Task Forward(Peer sender, string to, ChatEnvelope message, CancellationToken ct)
  {
    Peer? target;
    lock (_gate)
    {
      target = sender.Room.Peers.TryGetValue(to, out var found) ? found : null;
    }

    if (target is not null)
    {
      await Send(target, message with { From = sender.PeerId, To = target.PeerId }, ct);
    }
  }

  private static async Task HandleConnection(HttpContext context)
  {
    if (!context.WebSockets.IsWebSocketRequest)
    {
      context.Response.StatusCode = StatusCodes.Status400BadRequest;
      return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var ct = context.RequestAborted;
    ChatEnvelope? join;
    try
    {
      join = Deserialize(await Receive(socket, ct));
    }
    catch (Exception ex) when (ex is WebSocketException or JsonException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
    {
      return;
    }

    if (join is not { Type: "join" } || string.IsNullOrWhiteSpace(join.Room))
    {
      return;
    }

    var roomName = join.Room;
    var peer = await Join(roomName, socket, join.Name ?? "anonymous", ct);
    Console.WriteLine($"{peer.Name} ({peer.PeerId}) joined {roomName}.");

    try
    {
      while (socket.State == WebSocketState.Open)
      {
        var message = Deserialize(await Receive(socket, ct));
        if (message is null)
        {
          break;
        }

        if (message is { Type: "signal", To: { } to })
        {
          await Forward(peer, to, message, ct);
        }
      }
    }
    catch (Exception ex) when (ex is WebSocketException or JsonException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
    {
    }
    finally
    {
      await Leave(peer.Room, peer, CancellationToken.None);
      Console.WriteLine($"{peer.Name} ({peer.PeerId}) left {roomName}.");
    }
  }

  private static async Task<Peer> Join(string roomName, WebSocket socket, string name, CancellationToken ct)
  {
    List<(Peer Target, ChatEnvelope Message)> deliveries;
    Peer peer;
    lock (_gate)
    {
      if (!_rooms.TryGetValue(roomName, out var room))
      {
        room = new Room { Name = roomName };
        _rooms[roomName] = room;
      }

      room.NextId++;
      peer = new Peer($"P{room.NextId}", name, socket, room);
      room.Peers[peer.PeerId] = peer;

      var existing = room.Peers
        .Values
        .Where(p => !ReferenceEquals(p, peer))
        .Select(p => new PeerInfo(p.PeerId, p.Name))
        .ToList();

      deliveries = [(peer, new ChatEnvelope { Type = "welcome", PeerId = peer.PeerId, Peers = existing })];
      deliveries.AddRange(
        room.Peers.Values
          .Where(p => !ReferenceEquals(p, peer))
          .Select(other => (other, new ChatEnvelope { Type = "peer-joined", PeerId = peer.PeerId, Name = peer.Name })));
    }

    foreach (var (target, message) in deliveries)
    {
      await Send(target, message, ct);
    }

    return peer;
  }

  private static async Task Leave(Room room, Peer peer, CancellationToken ct)
  {
    List<(Peer Target, ChatEnvelope Message)> deliveries = [];
    lock (_gate)
    {
      if (!room.Peers.Remove(peer.PeerId))
      {
        return;
      }

      deliveries.AddRange(room.Peers.Values.Select(other => (other, new ChatEnvelope { Type = "peer-left", PeerId = peer.PeerId })));
      if (room.Peers.Count == 0)
      {
        _ = _rooms.Remove(room.Name);
      }
    }

    foreach (var (target, message) in deliveries)
    {
      await Send(target, message, ct);
    }
  }

  private static async Task<string?> Receive(WebSocket socket, CancellationToken ct)
  {
    var buffer = new byte[64 * 1024];
    using var accumulated = new MemoryStream();

    while (true)
    {
      WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, ct);

      if (result.MessageType == WebSocketMessageType.Close)
      {
        return null;
      }

      accumulated.Write(buffer, 0, result.Count);
      if (result.EndOfMessage)
      {
        // Decode once over the whole frame: a chunk boundary can split a multi-byte UTF-8
        // sequence, which per-chunk decoding would turn into replacement characters.
        return Encoding.UTF8.GetString(accumulated.ToArray());
      }

      if (accumulated.Length > 256 * 1024)
      {
        return null;
      }
    }
  }

  private static async Task Send(Peer peer, ChatEnvelope envelope, CancellationToken ct)
  {
    if (peer.Socket.State != WebSocketState.Open)
    {
      return;
    }

    var json = JsonSerializer.Serialize(envelope, ChatJson.Options);
    await peer.SendLock.WaitAsync(ct);

    try
    {
      await peer.Socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);
    }
    catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException)
    {
      // A peer that vanished or stopped reading is not this connection's failure.
    }
    finally
    {
      peer.SendLock.Release();
    }
  }

  private sealed class Peer(string peerId, string name, WebSocket socket, Room room)
  {
    public string Name { get; } = name;
    public string PeerId { get; } = peerId;
    public Room Room { get; } = room;
    public SemaphoreSlim SendLock { get; } = new(1, 1);
    public WebSocket Socket { get; } = socket;
  }
  private sealed class Room
  {
    public string Name { get; set; } = string.Empty;
    public int NextId { get; set; }
    public Dictionary<string, Peer> Peers { get; } = new(StringComparer.Ordinal);
  }
}
