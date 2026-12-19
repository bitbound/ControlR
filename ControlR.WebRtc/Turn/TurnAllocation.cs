using System.Net;
using System.Net.Sockets;
using System.Text;
using ControlR.WebRtc.Dtls;
using ControlR.WebRtc.Ice;
using ControlR.WebRtc.Stun;

namespace ControlR.WebRtc.Turn;

// One TURN allocation over UDP, RFC 8656, presented to the ICE agent as the socket behind a
// relayed candidate. It allocates with the long-term credential mechanism, keeps the allocation,
// its permissions, and its channel bindings alive, and carries data in indications or ChannelData.
public sealed class TurnAllocation : IIceTransport
{
  // RFC 8656 section 12: channel numbers run from 0x4000 through 0x4FFF.
  private const ushort FirstChannelNumber = 0x4000;
  private const ushort LastChannelNumber = 0x4FFF;

  // RFC 8656 section 9 expires a permission after 300 seconds and a Refresh request does not
  // renew it, so the allocation refreshes everything at half of that at most.
  private static readonly TimeSpan _maximumRefreshInterval = TimeSpan.FromSeconds(150);

  private readonly Dictionary<IPEndPoint, ushort> _boundChannels = [];
  private readonly StunClient _client = new();
  private readonly CancellationTokenSource _closed = new();
  private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
  private readonly object _gate = new();
  private readonly string? _password;
  private readonly Dictionary<ushort, IPEndPoint> _peersByChannel = [];
  private readonly Dictionary<IPAddress, Task> _permissions = [];
  private readonly IPEndPoint _server;
  private readonly UdpClient _udp;
  private readonly string? _username;

  private Authentication? _authentication;
  private int _disposeCompleted;
  private int _disposed;
  // A monotonic clock keeps a wall-clock adjustment from expiring the allocation early or holding a dead one alive.
  private long _expiresAtMs;
  private TimeSpan _lifetime;
  private ushort _nextChannelNumber = FirstChannelNumber;
  private Task? _receiveLoop;
  private Task? _refreshLoop;

  public TurnAllocation(TurnServer server, IPAddress baseAddress, Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
  {
    ArgumentNullException.ThrowIfNull(server);
    ArgumentNullException.ThrowIfNull(baseAddress);
    if (baseAddress.AddressFamily != server.EndPoint.AddressFamily)
    {
      throw new ArgumentException("The allocation socket must share the address family of the TURN server.", nameof(baseAddress));
    }

    if ((server.Username is null) != (server.Password is null))
    {
      throw new ArgumentException("A TURN server carries both a username and a password or neither.", nameof(server));
    }

    _delayAsync = delayAsync ?? Task.Delay;
    _password = server.Password;
    _server = server.EndPoint;
    _username = server.Username;

    // RFC 8656 section 7.1 recommends a local port nothing else uses for the allocation.
    _udp = new UdpClient(new IPEndPoint(baseAddress, 0));
    BaseEndPoint = (IPEndPoint)(_udp.Client.LocalEndPoint ?? throw new InvalidOperationException("A bound socket has a local endpoint."));
  }

  public event Action<ReadOnlyMemory<byte>, IPEndPoint>? DtlsDatagramReceived;
  public event Action<StunMessage, IPEndPoint>? RequestReceived;

  public IPEndPoint BaseEndPoint { get; }
  public TimeSpan Lifetime => _lifetime;
  public IPEndPoint? MappedEndPoint { get; private set; }
  public IPEndPoint? RelayedEndPoint { get; private set; }
  public string? RequestVerificationPassword { get; set; }

  private TimeSpan RefreshInterval => _lifetime / 2 < _maximumRefreshInterval ? _lifetime / 2 : _maximumRefreshInterval;

  public async Task AllocateAsync(CancellationToken cancellationToken)
  {
    ObjectDisposedException.ThrowIf(_disposed != 0, this);
    if (RelayedEndPoint is not null)
    {
      throw new InvalidOperationException("The allocation is already allocated.");
    }

    _receiveLoop ??= ReceiveLoopAsync(_closed.Token);
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
    var response = await RequestAsync(StunMessageType.AllocateRequest, AllocateAttributes, timeout.Token).ConfigureAwait(false);
    if (!response.TryGetEndpoint(StunAttributeType.XorRelayedAddress, out var relayed) || relayed is null)
    {
      throw new TurnException("The Allocate success response carries no XOR-RELAYED-ADDRESS. RFC 8656 section 7.3.");
    }

    if (!response.TryGetUInt32(StunAttributeType.Lifetime, out var lifetime))
    {
      throw new TurnException("The Allocate success response carries no LIFETIME. RFC 8656 section 7.3.");
    }

    RelayedEndPoint = relayed;
    MappedEndPoint = response.TryGetEndpoint(StunAttributeType.XorMappedAddress, out var mapped) ? mapped : null;
    _lifetime = TimeSpan.FromSeconds(lifetime);
    _expiresAtMs = Environment.TickCount64 + (long)_lifetime.TotalMilliseconds;
    _refreshLoop = Task.Run(() => RunRefreshAsync(_closed.Token), CancellationToken.None);
  }

  // RFC 8656 section 12.1. The server may send ChannelData from the moment the request leaves,
  // so the receive side learns the binding first and the send side waits for the confirmation.
  public async Task BindChannelAsync(IPEndPoint peer, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(peer);
    ThrowIfUnusable();
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
    ushort channel;
    lock (_gate)
    {
      // The number wraps inside the RFC 8656 section 12 range and skips any live binding.
      channel = _nextChannelNumber;
      while (_peersByChannel.ContainsKey(channel))
      {
        channel = channel == LastChannelNumber ? FirstChannelNumber : (ushort)(channel + 1);
      }

      _nextChannelNumber = channel == LastChannelNumber ? FirstChannelNumber : (ushort)(channel + 1);
      _peersByChannel[channel] = peer;
    }

    try
    {
      await RequestAsync(
          StunMessageType.ChannelBindRequest,
          transactionId => [StunAttribute.ChannelNumber(channel), StunAttribute.XorPeerAddress(peer, transactionId.Span)],
          timeout.Token).ConfigureAwait(false);
    }
    catch
    {
      lock (_gate)
      {
        _peersByChannel.Remove(channel);
      }

      throw;
    }

    lock (_gate)
    {
      if (_boundChannels.TryGetValue(peer, out var previous))
      {
        _peersByChannel.Remove(previous);
      }

      _boundChannels[peer] = channel;

      // ChannelBind created the permission server-side, so the mirror replaces any pending attempt.
      _permissions[peer.Address] = Task.CompletedTask;
    }
  }

  public void CancelRequest(ReadOnlySpan<byte> transactionId)
  {
    _client.CancelTransaction(transactionId);
  }

  public async ValueTask DisposeAsync()
  {
    // Abandon sets _disposed without running this cleanup, so idempotency needs its own flag.
    if (Interlocked.Exchange(ref _disposeCompleted, 1) != 0)
    {
      return;
    }

    var abandoned = Interlocked.Exchange(ref _disposed, 1) != 0;

    // The loops stop first, so no in-flight Refresh can reach the server after the delete.
    _closed.Cancel();
    try
    {
      await Task.WhenAll(_receiveLoop ?? Task.CompletedTask, _refreshLoop ?? Task.CompletedTask).ConfigureAwait(false);
    }
    catch (Exception)
    {
      // A faulted loop must not keep the token source, the delete, and the socket from being released.
    }
    finally
    {
      _closed.Dispose();
    }

    if (!abandoned && RelayedEndPoint is not null)
    {
      SendDelete();
    }

    _udp.Dispose();
  }

  // RFC 8445 section 7.2.1: a check through a relayed candidate needs a permission for the
  // peer's address first, and concurrent callers share one transaction per address.
  public async Task EnsurePermissionAsync(IPEndPoint peer, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(peer);
    ThrowIfUnusable();
    Task pending;
    lock (_gate)
    {
      pending = _permissions.TryGetValue(peer.Address, out var installed)
          ? installed
          : _permissions[peer.Address] = CreatePermissionAsync(peer.Address, cancellationToken);
    }

    try
    {
      await pending.ConfigureAwait(false);
    }
    catch
    {
      // A refused permission says nothing about the next attempt, so the next caller tries again.
      lock (_gate)
      {
        if (_permissions.TryGetValue(peer.Address, out var stored) && ReferenceEquals(stored, pending))
        {
          _permissions.Remove(peer.Address);
        }
      }

      throw;
    }
  }

  public void Send(ReadOnlySpan<byte> datagram, IPEndPoint remote)
  {
    ArgumentNullException.ThrowIfNull(remote);
    ThrowIfUnusable();
    ushort? channel;
    lock (_gate)
    {
      channel = _boundChannels.TryGetValue(remote, out var bound) ? bound : null;
    }

    if (channel is { } boundChannel)
    {
      var frame = new byte[TurnChannelData.HeaderLength + datagram.Length];
      TurnChannelData.Write(frame, boundChannel, datagram);
      _udp.Send(frame, _server);
      return;
    }

    SendIndication(remote, datagram);
  }

  public async Task<StunMessage?> SendRequestAsync(StunMessage request, string? password, IPEndPoint remote, CancellationToken cancellationToken)
  {
    ArgumentNullException.ThrowIfNull(request);
    ArgumentNullException.ThrowIfNull(remote);
    ThrowIfUnusable();
    try
    {
      await EnsurePermissionAsync(remote, cancellationToken).ConfigureAwait(false);
    }
    catch (TurnException)
    {
      // RFC 8445 section 7.2.5.2.3 scores a check that could not reach the peer as a failure,
      // the same as a timeout.
      return null;
    }

    return await _client.RequestAsync(
        request,
        password is null ? null : StunCredential.ShortTerm(password),
        (datagram, _) =>
        {
          SendIndication(remote, datagram);
          return Task.CompletedTask;
        },
        cancellationToken,
        remote).ConfigureAwait(false);
  }

  public void SendSigned(StunMessage message, string password, StunIntegrityAlgorithm algorithm, IPEndPoint remote)
  {
    ArgumentNullException.ThrowIfNull(message);
    ArgumentNullException.ThrowIfNull(password);
    ArgumentNullException.ThrowIfNull(remote);
    ThrowIfUnusable();
    SendIndication(remote, message.WriteSigned(password, algorithm));
  }

  private static IReadOnlyList<StunAttribute> AllocateAttributes(ReadOnlyMemory<byte> transactionId)
  {
    // RFC 8656 section 7.1 requires REQUESTED-TRANSPORT, and UDP is the only protocol it allows.
    return [StunAttribute.RequestedTransport()];
  }

  private static IReadOnlyList<StunAttribute> RefreshAttributes(ReadOnlyMemory<byte> transactionId)
  {
    return [];
  }

  // The server dropped the allocation, so the socket closes without the delete a deliberate
  // dispose sends.
  private void Abandon()
  {
    Interlocked.Exchange(ref _disposed, 1);
    _closed.Cancel();
    _udp.Dispose();
  }

  // RFC 8489 section 9.2.3.2: a request after the first carries the cached username, realm, and
  // nonce, all ahead of the integrity the client adds.
  private List<StunAttribute> AddAuthentication(List<StunAttribute> attributes, out Authentication? authentication)
  {
    lock (_gate)
    {
      authentication = _authentication;
      if (authentication is { } known)
      {
        attributes.Add(StunAttribute.Create(StunAttributeType.Username, known.Username));
        attributes.Add(StunAttribute.Create(StunAttributeType.Realm, known.Realm.Span));
        attributes.Add(StunAttribute.Create(StunAttributeType.Nonce, known.Nonce.Span));
      }
    }

    return attributes;
  }

  private async Task CreatePermissionAsync(IPAddress address, CancellationToken cancellationToken)
  {
    // The server ignores the port of a permission's XOR-PEER-ADDRESS. RFC 8656 section 10.1.
    using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
    await RequestAsync(
        StunMessageType.CreatePermissionRequest,
        transactionId => [StunAttribute.XorPeerAddress(new IPEndPoint(address, 0), transactionId.Span)],
        linked.Token).ConfigureAwait(false);
  }

  private void Deliver(ReadOnlyMemory<byte> data, IPEndPoint peer)
  {
    // RFC 8656 sections 11.4 and 12.6: data from an address with no permission is discarded,
    // which limits what a server tricked into permitting can reach.
    if (!HasPermission(peer.Address))
    {
      return;
    }

    try
    {
      if (DtlsRecordCodec.IsDtlsDatagram(data.Span))
      {
        DtlsDatagramReceived?.Invoke(data, peer);
        return;
      }

      // RFC 8445 section 7.3.1.2: the peer address the server saw is the one a check's response
      // and every later packet go back through.
      var verificationPassword = RequestVerificationPassword;
      if (StunMessage.TryParse(data.Span, verificationPassword, verificationPassword is not null, out var message, out _)
          && (message.IsRequest || message.IsIndication))
      {
        RequestReceived?.Invoke(message, peer);
      }
    }
    catch (Exception)
    {
      // A faulty subscriber must not leave the allocation deaf for the rest of the session.
    }
  }

  // A check's response rides inside the relay message, and its transaction expects the peer as
  // the address the answer came from. Everything else goes to the agent.
  private void DeliverRelayed(ReadOnlyMemory<byte> data, IPEndPoint peer)
  {
    if (!_client.TryHandleResponse(data.Span, peer))
    {
      Deliver(data, peer);
    }
  }

  private bool HasPermission(IPAddress address)
  {
    lock (_gate)
    {
      return _permissions.TryGetValue(address, out var installed) && installed.IsCompletedSuccessfully;
    }
  }

  private void OnChannelData(ReadOnlyMemory<byte> datagram)
  {
    if (!TurnChannelData.TryRead(datagram.Span, out var channel, out var data))
    {
      return;
    }

    IPEndPoint? peer;
    lock (_gate)
    {
      _peersByChannel.TryGetValue(channel, out peer);
    }

    // RFC 8656 section 12.6 silently discards ChannelData on a channel bound to no peer.
    if (peer is not null)
    {
      DeliverRelayed(datagram.Slice(TurnChannelData.HeaderLength, data.Length), peer);
    }
  }

  private void OnStunDatagram(ReadOnlyMemory<byte> datagram)
  {
    // RFC 8656 section 11.4 discards a Data indication that names no peer.
    if (!StunMessage.TryParse(datagram.Span, out var message, out _) || message.MessageType != StunMessageType.DataIndication)
    {
      _client.TryHandleResponse(datagram.Span, _server);
      return;
    }

    if (!message.TryGetEndpoint(StunAttributeType.XorPeerAddress, out var peer)
        || peer is null
        || !message.TryGetRaw(StunAttributeType.Data, out var data))
    {
      return;
    }

    DeliverRelayed(data, peer);
  }

  private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
  {
    try
    {
      while (true)
      {
        var received = await _udp.ReceiveAsync(cancellationToken).ConfigureAwait(false);
        if (received.Buffer.Length == 0 || !received.RemoteEndPoint.Equals(_server))
        {
          continue;
        }

        // RFC 7983 section 7: a STUN message opens with two zero bits, and a ChannelData message
        // with the bits 01, because its channel number lies in 0x4000 through 0x4FFF.
        switch (received.Buffer[0] & 0xC0)
        {
          case 0x40:
            OnChannelData(received.Buffer);
            break;
          case 0x00:
            OnStunDatagram(received.Buffer);
            break;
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

  private async Task RefreshAsync(CancellationToken cancellationToken)
  {
    IPAddress[] addresses;
    (IPEndPoint Peer, ushort Channel)[] channels;
    lock (_gate)
    {
      addresses = [.. _permissions.Keys];
      channels = [.. _boundChannels.Select(static pair => (pair.Key, pair.Value))];
    }

    foreach (var address in addresses)
    {
      await RequestAsync(
          StunMessageType.CreatePermissionRequest,
          transactionId => [StunAttribute.XorPeerAddress(new IPEndPoint(address, 0), transactionId.Span)],
          cancellationToken).ConfigureAwait(false);
    }

    // Rebinding a channel to its peer renews the binding and its permission. RFC 8656 section 12.1.
    foreach (var (peer, channel) in channels)
    {
      await RequestAsync(
          StunMessageType.ChannelBindRequest,
          transactionId => [StunAttribute.ChannelNumber(channel), StunAttribute.XorPeerAddress(peer, transactionId.Span)],
          cancellationToken).ConfigureAwait(false);
    }

    var response = await RequestAsync(StunMessageType.RefreshRequest, RefreshAttributes, cancellationToken).ConfigureAwait(false);
    if (!response.TryGetUInt32(StunAttributeType.Lifetime, out var lifetime))
    {
      throw new TurnException("The Refresh success response carries no LIFETIME. RFC 8656 section 8.3.");
    }

    // RFC 8656 section 7.3: the lifetime to keep is the one the server granted.
    _lifetime = TimeSpan.FromSeconds(lifetime);
    _expiresAtMs = Environment.TickCount64 + (long)_lifetime.TotalMilliseconds;
  }

  private async Task<StunMessage> RequestAsync(
      StunMessageType type,
      Func<ReadOnlyMemory<byte>, IReadOnlyList<StunAttribute>> buildAttributes,
      CancellationToken cancellationToken)
  {
    var staleNonceRetried = false;
    while (true)
    {
      var transactionId = StunMessage.GenerateTransactionId();
      var attributes = AddAuthentication([.. buildAttributes(transactionId)], out var authentication);
      var response = await _client.RequestAsync(
          new StunMessage(type, transactionId, attributes),
          authentication?.Credential,
          (datagram, token) => _udp.SendAsync(datagram, _server, token).AsTask(),
          cancellationToken,
          _server).ConfigureAwait(false);
      if (response is null)
      {
        throw new TurnException($"The TURN server did not answer the {type} request.");
      }

      if (response.IsSuccessResponse)
      {
        return response;
      }

      if (!response.TryGetErrorCode(out var errorCode))
      {
        throw new TurnException($"The TURN server refused the {type} request without an error code.");
      }

      // RFC 8489 section 9.2.3.1 sends the first request without credentials, and section 9.2.5
      // answers a 401 or a 438 with the realm and nonce the error carries.
      response.TryGetRaw(StunAttributeType.Realm, out var realm);
      response.TryGetRaw(StunAttributeType.Nonce, out var nonce);
      var challenge = errorCode.Code is 401 or 438 && realm.Length > 0 && nonce.Length > 0;
      if (!challenge)
      {
        throw new TurnException($"The TURN server refused the {type} request.", errorCode);
      }

      // RFC 8656 section 7.4: a 401 that follows the long-term credential flow means the server
      // rejects the credentials.
      if ((errorCode.Code == 401 && authentication is not null) || _username is null || _password is null)
      {
        throw new TurnException("The TURN server did not accept the credentials.", errorCode);
      }

      if (errorCode.Code == 438 && staleNonceRetried)
      {
        throw new TurnException("The TURN server kept rejecting the nonces it issued.", errorCode);
      }

      lock (_gate)
      {
        _authentication = new Authentication(
            StunCredential.LongTerm(_username, Encoding.UTF8.GetString(realm.Span), _password),
            _username,
            realm,
            nonce);
      }

      staleNonceRetried |= errorCode.Code == 438;
    }
  }

  // RFC 8656 sections 8, 9, and 12 let the allocation, the permissions, and the channel bindings
  // expire at different times, so one tick refreshes all three until the lifetime runs out.
  private async Task RunRefreshAsync(CancellationToken cancellationToken)
  {
    try
    {
      while (true)
      {
        await _delayAsync(RefreshInterval, cancellationToken).ConfigureAwait(false);
        if (Environment.TickCount64 >= _expiresAtMs)
        {
          Abandon();
          return;
        }

        try
        {
          await RefreshAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (TurnException exception)
        {
          // RFC 8656 section 8.3: a 437 on a refresh means the allocation no longer exists. Any
          // other refusal is retried at the next tick while the lifetime lasts.
          if (exception.ErrorCode?.Code == 437)
          {
            Abandon();
            return;
          }
        }
      }
    }
    catch (OperationCanceledException)
    {
    }
    catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
    {
      Abandon();
    }
  }

  // RFC 8656 section 8: a client that stops using an allocation SHOULD delete it with a Refresh
  // whose LIFETIME is zero. It goes out once without waiting for the answer.
  private void SendDelete()
  {
    Authentication? authentication;
    List<StunAttribute> attributes;
    lock (_gate)
    {
      authentication = _authentication;
      attributes = [StunAttribute.Create(StunAttributeType.Lifetime, 0u)];
      if (authentication is { } known)
      {
        attributes.Add(StunAttribute.Create(StunAttributeType.Username, known.Username));
        attributes.Add(StunAttribute.Create(StunAttributeType.Realm, known.Realm.Span));
        attributes.Add(StunAttribute.Create(StunAttributeType.Nonce, known.Nonce.Span));
      }
    }

    var request = new StunMessage(StunMessageType.RefreshRequest, StunMessage.GenerateTransactionId(), attributes);
    var datagram = authentication is null
        ? request.Write()
        : request.WriteSigned(authentication.Value.Credential, StunIntegrityAlgorithm.Sha1AndSha256);
    try
    {
      _udp.Send(datagram, _server);
    }
    catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
    {
    }
  }

  // RFC 8656 section 11.1: a Send indication names its peer in XOR-PEER-ADDRESS and is never
  // authenticated.
  private void SendIndication(IPEndPoint remote, ReadOnlySpan<byte> data)
  {
    var transactionId = StunMessage.GenerateTransactionId();
    var indication = new StunMessage(
        StunMessageType.SendIndication,
        transactionId,
        [StunAttribute.XorPeerAddress(remote, transactionId), StunAttribute.Create(StunAttributeType.Data, data)]);
    _udp.Send(indication.Write(), _server);
  }

  private void ThrowIfUnusable()
  {
    ObjectDisposedException.ThrowIf(_disposed != 0, this);
    if (RelayedEndPoint is null)
    {
      throw new InvalidOperationException("An allocation carries traffic only after AllocateAsync has completed.");
    }
  }

  private readonly record struct Authentication(
      StunCredential Credential,
      string Username,
      ReadOnlyMemory<byte> Realm,
      ReadOnlyMemory<byte> Nonce);
}
