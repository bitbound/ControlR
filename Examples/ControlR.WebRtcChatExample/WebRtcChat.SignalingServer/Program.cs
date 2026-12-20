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

  private static async Task Forward(Peer sender, string to, ChatEnvelope message)
  {
    Peer? target;
    lock (_gate)
    {
      target = sender.Room.Peers.TryGetValue(to, out var found) ? found : null;
    }

    if (target is not null)
    {
      await Send(target, message with { From = sender.PeerId, To = target.PeerId });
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

    var joinText = await Receive(socket, context.RequestAborted);
    var join = JsonSerializer.Deserialize<ChatEnvelope>(joinText ?? string.Empty, ChatJson.Options);

    if (join is not { Type: "join" } || string.IsNullOrWhiteSpace(join.Room))
    {
      return;
    }

    var roomName = join.Room;
    var peer = Join(roomName, socket, join.Name ?? "anonymous");
    Console.WriteLine($"{peer.Name} ({peer.PeerId}) joined {roomName}.");

    try
    {
      while (socket.State == WebSocketState.Open)
      {
        var text = await Receive(socket, context.RequestAborted);
        if (text is null)
        {
          break;
        }

        var message = JsonSerializer.Deserialize<ChatEnvelope>(text, ChatJson.Options);
        if (message is { Type: "signal", To: { } to })
        {
          await Forward(peer, to, message);
        }
      }
    }
    catch (WebSocketException)
    {
    }
    finally
    {
      Leave(peer.Room, peer);
      Console.WriteLine($"{peer.Name} ({peer.PeerId}) left {roomName}.");
    }
  }

  private static Peer Join(string roomName, WebSocket socket, string name)
  {
    lock (_gate)
    {
      if (!_rooms.TryGetValue(roomName, out var room))
      {
        room = new Room { Name = roomName };
        _rooms[roomName] = room;
      }

      room.NextId++;
      var peer = new Peer($"P{room.NextId}", name, socket, room);
      room.Peers[peer.PeerId] = peer;

      var existing = room.Peers
        .Values
        .Where(p => !ReferenceEquals(p, peer))
        .Select(p => new PeerInfo(p.PeerId, p.Name))
        .ToList();

      _ = Send(peer, new ChatEnvelope { Type = "welcome", PeerId = peer.PeerId, Peers = existing });
      foreach (var other in room.Peers.Values.Where(p => !ReferenceEquals(p, peer)))
      {
        _ = Send(other, new ChatEnvelope { Type = "peer-joined", PeerId = peer.PeerId, Name = peer.Name });
      }

      return peer;
    }
  }

  private static void Leave(Room room, Peer peer)
  {
    lock (_gate)
    {
      if (!room.Peers.Remove(peer.PeerId))
      {
        return;
      }

      foreach (var other in room.Peers.Values)
      {
        _ = Send(other, new ChatEnvelope { Type = "peer-left", PeerId = peer.PeerId });
      }

      if (room.Peers.Count == 0)
      {
        _ = _rooms.Remove(room.Name);
      }
    }
  }

  private static async Task<string?> Receive(WebSocket socket, CancellationToken ct)
  {
    var buffer = new byte[64 * 1024];
    var text = new StringBuilder();

    while (true)
    {
      WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, ct);

      if (result.MessageType == WebSocketMessageType.Close)
      {
        return null;
      }

      _ = text.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
      if (result.EndOfMessage)
      {
        return text.ToString();
      }

      if (text.Length > 256 * 1024)
      {
        return null;
      }
    }
  }

  private static async Task Send(Peer peer, ChatEnvelope envelope)
  {
    if (peer.Socket.State != WebSocketState.Open)
    {
      return;
    }

    var json = JsonSerializer.Serialize(envelope, ChatJson.Options);
    await peer.SendLock.WaitAsync();

    try
    {
      await peer.Socket.SendAsync(
        Encoding.UTF8.GetBytes(json),
        WebSocketMessageType.Text,
        true,
        CancellationToken.None);
    }
    catch (WebSocketException)
    {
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
