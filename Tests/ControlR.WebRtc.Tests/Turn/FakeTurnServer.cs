using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ControlR.WebRtc.Stun;
using ControlR.WebRtc.Turn;

namespace ControlR.WebRtc.Tests.Turn;

// Enough of RFC 8656 on loopback to pin the client: the 401 and nonce exchange of the long-term
// credential mechanism, Allocate, Refresh, CreatePermission, and ChannelBind, and one relayed port
// per allocation. Its views belong to the first allocation, and sent datagrams are kept raw.
internal sealed class FakeTurnServer : IAsyncDisposable
{
  private readonly CancellationTokenSource _closed = new();
  private readonly StunCredential? _credential;
  private readonly object _gate = new();
  private readonly uint _lifetime;
  private readonly string _realm;
  private readonly uint _refreshLifetime;
  private readonly bool _refuseRefresh;
  private readonly bool _rejectCredentials;
  private readonly List<RelayPort> _relays = [];
  private readonly List<UdpClient> _relaySockets = [];
  private readonly bool _relayWithoutPermission;
  private readonly ConcurrentQueue<byte[]> _requests = new();
  private readonly bool _requireCredentials;
  private readonly UdpClient _serverSocket;
  private readonly bool _silent;

  private Task? _loop;
  private ReadOnlyMemory<byte> _nonce;
  private int _staleNoncesLeft;

  public FakeTurnServer(
      bool requireCredentials = true,
      uint lifetime = 600,
      uint refreshLifetime = 600,
      bool rejectCredentials = false,
      bool staleNonceOnce = false,
      bool refuseRefresh = false,
      bool relayWithoutPermission = false,
      bool silent = false,
      string username = "user",
      string realm = "example.org",
      string password = "pass")
  {
    _requireCredentials = requireCredentials;
    _lifetime = lifetime;
    _refreshLifetime = refreshLifetime;
    _rejectCredentials = rejectCredentials;
    _staleNoncesLeft = staleNonceOnce ? 1 : 0;
    _refuseRefresh = refuseRefresh;
    _relayWithoutPermission = relayWithoutPermission;
    _silent = silent;
    _realm = realm;
    _credential = requireCredentials ? StunCredential.LongTerm(username, realm, password) : null;
    _serverSocket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    EndPoint = LocalEndPointOf(_serverSocket);
  }

  // Fires for each request the client sent, with its raw datagram.
  public event Action<StunMessage, byte[]>? Request;

  // The channel bindings of the first allocation, by channel number.
  public IReadOnlyDictionary<ushort, IPEndPoint> Channels => FirstRelay().Channels;
  public StunCredential? Credential => _credential;
  public IPEndPoint EndPoint { get; }

  // The nonce the server issued last, as the raw NONCE value.
  public ReadOnlyMemory<byte> LastNonce
  {
    get
    {
      lock (_gate)
      {
        return _nonce;
      }
    }
  }

  // The addresses the first allocation holds a permission for.
  public IReadOnlyCollection<IPAddress> Permissions => FirstRelay().Permissions;
  public IPEndPoint RelayedEndPoint => FirstRelay().EndPoint;

  // Every STUN datagram the client sent, raw and in order.
  public IReadOnlyList<byte[]> Requests => [.. _requests];

  public static StunMessageType MessageTypeOf(byte[] datagram)
  {
    return (StunMessageType)BinaryPrimitives.ReadUInt16BigEndian(datagram);
  }

  public async ValueTask DisposeAsync()
  {
    _closed.Cancel();
    RelayPort[] relays;
    UdpClient[] sockets;
    lock (_gate)
    {
      relays = [.. _relays];
      sockets = [.. _relaySockets];
    }

    Task loops = Task.WhenAll([_loop ?? Task.CompletedTask, .. relays.Select(static relay => relay.Loop)]);

    // The loops must end before their sockets are disposed, or a response send races the dispose.
    // Cancellation ends them; a receive that ignores it is forced out by a dispose after a grace window.
    if (await Task.WhenAny(loops, Task.Delay(TimeSpan.FromMilliseconds(250))).ConfigureAwait(false) != loops)
    {
      _serverSocket.Dispose();
      foreach (var socket in sockets)
      {
        socket.Dispose();
      }
    }

    await loops.ConfigureAwait(false);
    _serverSocket.Dispose();
    foreach (var socket in sockets)
    {
      socket.Dispose();
    }

    _closed.Dispose();
  }

  // Parses a recorded datagram the way the server saw it, which validates the integrity of a
  // signed request against the server's key.
  public StunMessage Parse(byte[] datagram)
  {
    Assert.True(StunMessage.TryParse(datagram, _credential, false, out var message, out var error), error);
    return message;
  }

  public void Start()
  {
    _loop = RunAsync(_closed.Token);
  }

  private static bool IsSigned(StunMessage message)
  {
    return message.Contains(StunAttributeType.MessageIntegrity) || message.Contains(StunAttributeType.MessageIntegritySha256);
  }

  private static IPEndPoint LocalEndPointOf(UdpClient socket)
  {
    return (IPEndPoint)(socket.Client.LocalEndPoint ?? throw new InvalidOperationException("A bound socket has a local endpoint."));
  }

  private byte[] Answer(StunMessage request, IReadOnlyList<StunAttribute> attributes, bool signed)
  {
    var response = new StunMessage((StunMessageType)((ushort)request.MessageType | 0x0100), request.TransactionId, attributes);
    return Sign(response, signed);
  }

  private byte[] Error(StunMessage request, int code, string reason, bool signed, bool withNonce)
  {
    List<StunAttribute> attributes = [StunAttribute.ErrorCode(code, reason)];
    if (withNonce)
    {
      var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
      lock (_gate)
      {
        _nonce = Encoding.UTF8.GetBytes(nonce);
      }

      attributes.Add(StunAttribute.Create(StunAttributeType.Nonce, nonce));
      attributes.Add(StunAttribute.Create(StunAttributeType.Realm, _realm));
    }

    var response = new StunMessage((StunMessageType)((ushort)request.MessageType | 0x0110), request.TransactionId, attributes);
    return Sign(response, signed);
  }

  private RelayPort? FindRelay(IPEndPoint client)
  {
    lock (_gate)
    {
      return _relays.FirstOrDefault(relay => relay.Client.Equals(client));
    }
  }

  private RelayPort FirstRelay()
  {
    lock (_gate)
    {
      return _relays.FirstOrDefault() ?? throw new InvalidOperationException("The server holds no allocation yet.");
    }
  }

  private byte[]? Handle(StunMessage request, IPEndPoint from, bool signed, RelayPort? relay)
  {
    if (_silent)
    {
      return null;
    }

    // RFC 8489 section 9.2.4: a request without integrity draws a 401 carrying the realm and a nonce.
    if (signed)
    {
      if (_rejectCredentials)
      {
        return Error(request, 401, "Unauthorized", signed, withNonce: false);
      }

      if (Interlocked.Exchange(ref _staleNoncesLeft, 0) == 1)
      {
        return Error(request, 438, "Stale Nonce", signed, withNonce: true);
      }
    }
    else if (_requireCredentials)
    {
      return Error(request, 401, "Unauthorized", signed, withNonce: true);
    }

    switch (request.MessageType)
    {
      case StunMessageType.AllocateRequest:
        if (!request.TryGetRaw(StunAttributeType.RequestedTransport, out var transport) || transport.Span[0] != 17)
        {
          return Error(request, 400, "Bad Request", signed, withNonce: false);
        }

        // RFC 8656 section 7.2: every allocation gets its own relayed transport address.
        var allocated = new RelayPort { Client = from, Socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)) };
        allocated.Loop = RunRelayedAsync(allocated, _closed.Token);
        lock (_gate)
        {
          _relays.Add(allocated);
          _relaySockets.Add(allocated.Socket);
        }

        return Answer(
            request,
            [
              StunAddress.CreateXorAddress(StunAttributeType.XorRelayedAddress, allocated.EndPoint, request.TransactionId.Span),
              StunAddress.CreateXorAddress(StunAttributeType.XorMappedAddress, from, request.TransactionId.Span),
              StunAttribute.Create(StunAttributeType.Lifetime, _lifetime),
            ],
            signed);

      case StunMessageType.RefreshRequest:
        // RFC 8656 section 5: a request on a 5-tuple with no allocation is a 437.
        if (relay is null || _refuseRefresh)
        {
          return Error(request, 437, "Allocation Mismatch", signed, withNonce: false);
        }

        // RFC 8656 section 8.2: a lifetime of zero deletes the allocation, a requested lifetime
        // is capped at the maximum, and a request without one gets the default lifetime.
        var requested = request.TryGetUInt32(StunAttributeType.Lifetime, out var lifetime) ? lifetime : _refreshLifetime;
        if (requested == 0)
        {
          lock (_gate)
          {
            _relays.Remove(relay);
          }
        }

        return Answer(request, [StunAttribute.Create(StunAttributeType.Lifetime, Math.Min(requested, _refreshLifetime))], signed);

      case StunMessageType.CreatePermissionRequest:
        if (relay is null)
        {
          return Error(request, 437, "Allocation Mismatch", signed, withNonce: false);
        }

        foreach (var attribute in request.Attributes.Where(static candidate => candidate.Type == StunAttributeType.XorPeerAddress))
        {
          if (StunAddress.TryDecode(attribute, request.TransactionId.Span, true, out var peer) && peer is not null)
          {
            lock (_gate)
            {
              relay.Permissions.Add(peer.Address);
            }
          }
        }

        return Answer(request, [], signed);

      case StunMessageType.ChannelBindRequest:
        if (relay is null)
        {
          return Error(request, 437, "Allocation Mismatch", signed, withNonce: false);
        }

        if (request.TryGetRaw(StunAttributeType.ChannelNumber, out var number)
            && request.TryGetEndpoint(StunAttributeType.XorPeerAddress, out var bound)
            && bound is not null)
        {
          lock (_gate)
          {
            relay.Channels[BinaryPrimitives.ReadUInt16BigEndian(number.Span)] = bound;
            relay.Permissions.Add(bound.Address);
          }
        }

        return Answer(request, [], signed);

      default:
        return Error(request, 400, "Bad Request", signed, withNonce: false);
    }
  }

  private void RaiseRequest(StunMessage message, byte[] datagram)
  {
    try
    {
      Request?.Invoke(message, datagram);
    }
    catch (Exception)
    {
    }
  }

  private async Task RunAsync(CancellationToken cancellationToken)
  {
    try
    {
      while (true)
      {
        var received = await _serverSocket.ReceiveAsync(cancellationToken).ConfigureAwait(false);
        var datagram = received.Buffer;
        var from = received.RemoteEndPoint;
        if (datagram.Length == 0)
        {
          continue;
        }

        if ((datagram[0] & 0xC0) == 0x40)
        {
          // RFC 8656 section 12.6: the server relays the application data of a ChannelData message
          // to the peer its channel is bound to, from that allocation's relayed address.
          if (TurnChannelData.TryRead(datagram, out var channel, out var data)
              && FindRelay(from) is { } channelRelay
              && channelRelay.Channels.TryGetValue(channel, out var channelPeer))
          {
            channelRelay.Socket.Send(data.ToArray(), channelPeer);
          }

          continue;
        }

        if (!StunMessage.TryParse(datagram, _credential, false, out var message, out _))
        {
          continue;
        }

        _requests.Enqueue(datagram);

        if (message.MessageType == StunMessageType.SendIndication
            && message.TryGetEndpoint(StunAttributeType.XorPeerAddress, out var peer)
            && peer is not null
            && message.TryGetRaw(StunAttributeType.Data, out var payload))
        {
          RaiseRequest(message, datagram);
          // RFC 8656 section 11.2 relays the DATA attribute to XOR-PEER-ADDRESS from the relayed
          // address of the allocation the indication arrived on.
          if (FindRelay(from) is { } sending)
          {
            sending.Socket.Send(payload.ToArray(), peer);
          }

          continue;
        }

        if (!message.IsRequest)
        {
          RaiseRequest(message, datagram);
          continue;
        }

        var response = Handle(message, from, IsSigned(message), FindRelay(from));
        // Raised after Handle so a test waiting on this request observes the state the request created.
        RaiseRequest(message, datagram);
        if (response is not null)
        {
          _serverSocket.Send(response, from);
        }
      }
    }
    catch (OperationCanceledException)
    {
    }
    catch (ObjectDisposedException)
    {
    }
    catch (SocketException)
    {
    }
  }

  private async Task RunRelayedAsync(RelayPort relay, CancellationToken cancellationToken)
  {
    try
    {
      while (true)
      {
        var received = await relay.Socket.ReceiveAsync(cancellationToken).ConfigureAwait(false);
        var peer = received.RemoteEndPoint;
        ushort? channel;
        lock (_gate)
        {
          channel = null;
          foreach (var binding in relay.Channels)
          {
            if (binding.Value.Equals(peer))
            {
              channel = binding.Key;
            }
          }
        }

        // RFC 8656 section 9: without a permission the server silently discards the datagram.
        if (!_relayWithoutPermission && !relay.Permissions.Contains(peer.Address))
        {
          continue;
        }

        if (channel is { } bound)
        {
          var frame = new byte[TurnChannelData.HeaderLength + received.Buffer.Length];
          TurnChannelData.Write(frame, bound, received.Buffer);
          _serverSocket.Send(frame, relay.Client);
          continue;
        }

        // RFC 8656 section 11.3: a peer with a permission and no channel reaches the client in
        // a Data indication.
        var transactionId = StunMessage.GenerateTransactionId();
        var indication = new StunMessage(
            StunMessageType.DataIndication,
            transactionId,
            [StunAttribute.XorPeerAddress(peer, transactionId), StunAttribute.Create(StunAttributeType.Data, received.Buffer)]);
        _serverSocket.Send(indication.Write(), relay.Client);
      }
    }
    catch (OperationCanceledException)
    {
    }
    catch (ObjectDisposedException)
    {
    }
    catch (SocketException)
    {
    }
  }

  private byte[] Sign(StunMessage response, bool signed)
  {
    return signed && _credential is not null
        ? response.WriteSigned(_credential, StunIntegrityAlgorithm.Sha1)
        : response.Write();
  }

  // The relayed transport address of one allocation and what the server keeps with it.
  private sealed class RelayPort
  {
    public Dictionary<ushort, IPEndPoint> Channels { get; } = [];
    public required IPEndPoint Client { get; init; }
    public IPEndPoint EndPoint => (IPEndPoint)(Socket.Client.LocalEndPoint ?? throw new InvalidOperationException("A bound socket has a local endpoint."));
    public Task Loop { get; set; } = Task.CompletedTask;
    public HashSet<IPAddress> Permissions { get; } = [];
    public required UdpClient Socket { get; init; }
  }
}
