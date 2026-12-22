using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using ControlR.WebRtc.Stun;
using ControlR.WebRtc.Turn;

namespace ControlR.WebRtc.Tests.Turn;

// Each test runs the client against the in-process fake TURN server over loopback, so every
// assertion is about datagrams that crossed a socket.
public class TurnAllocationTests
{
  private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(5);

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task AllocateAsync_WhenTheServerDemandsCredentials_RetriesWithTheLongTermCredential()
  {
    await using var server = new FakeTurnServer(lifetime: 1200);
    server.Start();
    await using var allocation = NewAllocation(server);
    using var cancellation = new CancellationTokenSource(_timeout);

    await allocation.AllocateAsync(cancellation.Token);

    var requests = server.Requests;
    Assert.Equal(2, requests.Count);

    // RFC 8489 section 9.2.3.1 sends the first request as if no authentication applied.
    var first = server.Parse(requests[0]);
    Assert.Equal(StunMessageType.AllocateRequest, first.MessageType);
    Assert.True(first.TryGetRaw(StunAttributeType.RequestedTransport, out var transport));
    Assert.Equal(new byte[] { 17, 0, 0, 0 }, transport.ToArray());
    Assert.False(first.Contains(StunAttributeType.Username));
    Assert.False(first.Contains(StunAttributeType.MessageIntegrity));

    // The retry carries the username, the realm, and the nonce the 401 gave, and its integrity
    // validates against the key derived from the long-term credential.
    Assert.True(StunMessage.TryParse(requests[1], server.Credential, true, out _, out var integrityError), integrityError);
    var second = server.Parse(requests[1]);
    Assert.Equal("user", second.TryGetString(StunAttributeType.Username, out var username) ? username : null);
    Assert.Equal("example.org", second.TryGetString(StunAttributeType.Realm, out var realm) ? realm : null);
    Assert.Equal(server.LastNonce.ToArray(), second.TryGetRaw(StunAttributeType.Nonce, out var nonce) ? nonce.ToArray() : []);

    Assert.Equal(server.RelayedEndPoint, allocation.RelayedEndPoint);
    Assert.Equal(allocation.BaseEndPoint, allocation.MappedEndPoint);
    Assert.Equal(TimeSpan.FromSeconds(1200), allocation.Lifetime);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task AllocateAsync_WhenTheServerIsSilent_EndsWhenCancelled()
  {
    await using var server = new FakeTurnServer(silent: true);
    server.Start();
    await using var allocation = NewAllocation(server);
    using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => allocation.AllocateAsync(cancellation.Token));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task AllocateAsync_WhenTheServerNeedsNoCredentials_AcceptsTheUnsignedAllocate()
  {
    await using var server = new FakeTurnServer(requireCredentials: false);
    server.Start();
    await using var allocation = new TurnAllocation(new TurnServer(server.EndPoint), IPAddress.Loopback);
    using var cancellation = new CancellationTokenSource(_timeout);

    await allocation.AllocateAsync(cancellation.Token);

    var request = server.Parse(Assert.Single(server.Requests));
    Assert.Equal(StunMessageType.AllocateRequest, request.MessageType);
    Assert.False(request.Contains(StunAttributeType.MessageIntegrity));
    Assert.NotNull(allocation.RelayedEndPoint);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task AllocateAsync_WhenTheServerRejectsTheCredentials_ThrowsWithTheErrorCode()
  {
    await using var server = new FakeTurnServer(rejectCredentials: true);
    server.Start();
    await using var allocation = NewAllocation(server);
    using var cancellation = new CancellationTokenSource(_timeout);

    var exception = await Assert.ThrowsAsync<TurnException>(() => allocation.AllocateAsync(cancellation.Token));

    Assert.Equal(401, exception.ErrorCode?.Code);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task AllocateAsync_WhenTheServerStalesItsNonceOnce_RetriesOnceWithTheNewNonce()
  {
    // RFC 8489 section 9.2.5: a 438 is retried with the nonce it carries.
    await using var server = new FakeTurnServer(staleNonceOnce: true);
    server.Start();
    await using var allocation = NewAllocation(server);
    using var cancellation = new CancellationTokenSource(_timeout);

    await allocation.AllocateAsync(cancellation.Token);

    var requests = server.Requests;
    Assert.Equal(3, requests.Count);
    var refused = server.Parse(requests[1]);
    var accepted = server.Parse(requests[2]);
    Assert.NotEqual(server.LastNonce.ToArray(), refused.TryGetRaw(StunAttributeType.Nonce, out var stale) ? stale.ToArray() : []);
    Assert.Equal(server.LastNonce.ToArray(), accepted.TryGetRaw(StunAttributeType.Nonce, out var fresh) ? fresh.ToArray() : []);
    Assert.NotNull(allocation.RelayedEndPoint);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task BindChannelAsync_AfterwardsCarriesDataInChannelDataBothWays()
  {
    await using var server = new FakeTurnServer();
    server.Start();
    await using var allocation = await AllocatedAsync(server);
    using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint!;
    using var cancellation = new CancellationTokenSource(_timeout);
    var received = new TaskCompletionSource<(byte[] Datagram, IPEndPoint Peer)>(TaskCreationOptions.RunContinuationsAsynchronously);
    allocation.DtlsDatagramReceived += (datagram, sender) => received.TrySetResult((datagram.ToArray(), sender));

    await allocation.BindChannelAsync(peerEndPoint, cancellation.Token);

    // RFC 8656 section 12: the first channel number is 0x4000, and the server now uses
    // ChannelData for this peer.
    Assert.Equal(peerEndPoint, server.Channels[0x4000]);
    var bind = server.Parse(Assert.Single(server.Requests, raw => FakeTurnServer.MessageTypeOf(raw) == StunMessageType.ChannelBindRequest));
    Assert.Equal(new byte[] { 0x40, 0x00, 0, 0 }, bind.TryGetRaw(StunAttributeType.ChannelNumber, out var number) ? number.ToArray() : []);
    var sendsBefore = server.Requests.Count(raw => FakeTurnServer.MessageTypeOf(raw) == StunMessageType.SendIndication);

    allocation.Send([0x16, 0xfe, 0xfd, 4], peerEndPoint);

    var outbound = await peer.ReceiveAsync(cancellation.Token);
    Assert.Equal(new byte[] { 0x16, 0xfe, 0xfd, 4 }, outbound.Buffer);
    Assert.Equal(sendsBefore, server.Requests.Count(raw => FakeTurnServer.MessageTypeOf(raw) == StunMessageType.SendIndication));

    peer.Send([0x14, 0xfe, 0xfd, 5, 6], server.RelayedEndPoint);

    var inbound = await received.Task.WaitAsync(cancellation.Token);
    Assert.Equal(new byte[] { 0x14, 0xfe, 0xfd, 5, 6 }, inbound.Datagram);
    Assert.Equal(peerEndPoint, inbound.Peer);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DisposeAsync_AfterAllocation_SendsARefreshWithLifetimeZero()
  {
    await using var server = new FakeTurnServer();
    server.Start();
    var allocation = await AllocatedAsync(server);
    using var cancellation = new CancellationTokenSource(_timeout);
    var deleted = new TaskCompletionSource<StunMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    server.Request += (message, _) =>
    {
      if (message.MessageType == StunMessageType.RefreshRequest)
      {
        deleted.TrySetResult(message);
      }
    };

    await allocation.DisposeAsync();

    var refresh = await deleted.Task.WaitAsync(cancellation.Token);
    Assert.True(refresh.TryGetUInt32(StunAttributeType.Lifetime, out var lifetime));
    Assert.Equal(0u, lifetime);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DtlsDatagramReceived_WhenAPermittedPeerSendsDTLS_RaisesItWithThePeerAddress()
  {
    await using var server = new FakeTurnServer();
    server.Start();
    await using var allocation = await AllocatedAsync(server);
    using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint!;
    using var cancellation = new CancellationTokenSource(_timeout);
    var received = new TaskCompletionSource<(byte[] Datagram, IPEndPoint Peer)>(TaskCreationOptions.RunContinuationsAsynchronously);
    allocation.DtlsDatagramReceived += (datagram, sender) => received.TrySetResult((datagram.ToArray(), sender));
    await allocation.EnsurePermissionAsync(peerEndPoint, TestContext.Current.CancellationToken);

    peer.Send([0x16, 0xfe, 0xfd, 9, 8], server.RelayedEndPoint);

    var result = await received.Task.WaitAsync(cancellation.Token);
    Assert.Equal(new byte[] { 0x16, 0xfe, 0xfd, 9, 8 }, result.Datagram);
    Assert.Equal(peerEndPoint, result.Peer);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DtlsDatagramReceived_WhenTheServerRelaysFromAnAddressWithNoPermission_DropsIt()
  {
    // RFC 8656 section 11.4: the client discards data from an address it holds no permission
    // for, in case the server was tricked into permitting it.
    await using var server = new FakeTurnServer(relayWithoutPermission: true);
    server.Start();
    await using var allocation = await AllocatedAsync(server);
    using var stranger = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0));
    using var cancellation = new CancellationTokenSource(_timeout);
    var received = 0;
    allocation.DtlsDatagramReceived += (_, _) => Interlocked.Increment(ref received);

    stranger.Send([0x16, 0xfe, 0xfd, 9, 8], server.RelayedEndPoint);
    await Task.Delay(TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);

    Assert.Equal(0, received);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task EnsurePermissionAsync_SendsCreatePermissionForThePeerAddress()
  {
    await using var server = new FakeTurnServer();
    server.Start();
    await using var allocation = await AllocatedAsync(server);
    var peer = new IPEndPoint(IPAddress.Parse("192.0.2.10"), 5555);

    await allocation.EnsurePermissionAsync(peer, TestContext.Current.CancellationToken);

    Assert.Equal([peer.Address], server.Permissions);
    var request = server.Parse(Assert.Single(server.Requests, raw => FakeTurnServer.MessageTypeOf(raw) == StunMessageType.CreatePermissionRequest));
    Assert.True(request.TryGetEndpoint(StunAttributeType.XorPeerAddress, out var requested));
    Assert.Equal(new IPEndPoint(peer.Address, 0), requested);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RequestReceived_WhenAPermittedPeerSendsACheck_AnswersThroughTheRelay()
  {
    // RFC 8445 section 7.3.1.2: the source address for the check is the peer address of the
    // Data indication, and the answer goes back through the relay to that peer.
    await using var server = new FakeTurnServer();
    server.Start();
    await using var allocation = await AllocatedAsync(server);
    allocation.RequestVerificationPassword = "localpass";
    using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint!;
    using var cancellation = new CancellationTokenSource(_timeout);
    var checkedRequest = new TaskCompletionSource<(StunMessage Message, IPEndPoint Peer)>(TaskCreationOptions.RunContinuationsAsynchronously);
    allocation.RequestReceived += (message, sender) =>
    {
      checkedRequest.TrySetResult((message, sender));
      allocation.SendSigned(
          new StunMessage(StunMessageType.BindingSuccessResponse, message.TransactionId, []),
          "localpass",
          StunIntegrityAlgorithm.Sha1,
          sender);
    };
    await allocation.EnsurePermissionAsync(peerEndPoint, TestContext.Current.CancellationToken);
    var check = new StunMessage(
        StunMessageType.BindingRequest,
        StunMessage.GenerateTransactionId(),
        [StunAttribute.Create(StunAttributeType.Username, "local:remote"), StunAttribute.Create(StunAttributeType.Priority, 1853824767u)]);

    peer.Send(check.WriteSigned("localpass", StunIntegrityAlgorithm.Sha1), server.RelayedEndPoint);

    var inbound = await checkedRequest.Task.WaitAsync(cancellation.Token);
    Assert.Equal(check.TransactionId.ToArray(), inbound.Message.TransactionId.ToArray());
    Assert.Equal(peerEndPoint, inbound.Peer);
    var answer = await peer.ReceiveAsync(cancellation.Token);
    Assert.Equal(server.RelayedEndPoint, answer.RemoteEndPoint);
    Assert.True(StunMessage.TryParse(answer.Buffer, "localpass", true, out var response, out var error), error);
    Assert.Equal(StunMessageType.BindingSuccessResponse, response.MessageType);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RunRefresh_OnEachTick_RenewsThePermissionsTheChannelAndTheAllocation()
  {
    await using var server = new FakeTurnServer(lifetime: 600, refreshLifetime: 900);
    server.Start();
    var ticks = Channel.CreateUnbounded<bool>();
    await using var allocation = new TurnAllocation(
        new TurnServer(server.EndPoint, "user", "pass"),
        IPAddress.Loopback,
        (duration, token) => ticks.Reader.ReadAsync(token).AsTask());
    using var cancellation = new CancellationTokenSource(_timeout);
    await allocation.AllocateAsync(cancellation.Token);
    using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint!;
    await allocation.EnsurePermissionAsync(peerEndPoint, TestContext.Current.CancellationToken);
    await allocation.BindChannelAsync(peerEndPoint, cancellation.Token);
    var refreshed = new TaskCompletionSource<StunMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    server.Request += (message, _) =>
    {
      if (message.MessageType == StunMessageType.RefreshRequest)
      {
        refreshed.TrySetResult(message);
      }
    };
    var requestsBefore = server.Requests.Count;

    ticks.Writer.TryWrite(true);

    var refresh = await refreshed.Task.WaitAsync(cancellation.Token);
    var after = server.Requests.Skip(requestsBefore).Select(server.Parse).Select(static message => message.MessageType).ToArray();
    Assert.Equal(
        [StunMessageType.CreatePermissionRequest, StunMessageType.ChannelBindRequest, StunMessageType.RefreshRequest],
        after);
    Assert.Equal(TimeSpan.FromSeconds(900), allocation.Lifetime);
    Assert.False(refresh.Contains(StunAttributeType.Lifetime));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RunRefresh_WhenTheServerReportsAllocationMismatch_AbandonsTheAllocation()
  {
    await using var server = new FakeTurnServer(refuseRefresh: true);
    server.Start();
    var ticks = Channel.CreateUnbounded<bool>();
    await using var allocation = new TurnAllocation(
        new TurnServer(server.EndPoint, "user", "pass"),
        IPAddress.Loopback,
        (duration, token) => ticks.Reader.ReadAsync(token).AsTask());
    using var cancellation = new CancellationTokenSource(_timeout);
    await allocation.AllocateAsync(cancellation.Token);
    var refused = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    server.Request += (message, _) =>
    {
      if (message.MessageType == StunMessageType.RefreshRequest)
      {
        refused.TrySetResult(true);
      }
    };

    ticks.Writer.TryWrite(true);
    await refused.Task.WaitAsync(cancellation.Token);
    await allocation.DisposeAsync();

    // RFC 8656 section 8.3: a 437 on a refresh means the allocation no longer exists.
    Assert.Throws<ObjectDisposedException>(() => allocation.Send([1], new IPEndPoint(IPAddress.Loopback, 9)));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task SendRequestAsync_CarriesTheRequestInASendIndicationAndTakesTheResponseFromTheDataIndication()
  {
    await using var server = new FakeTurnServer();
    server.Start();
    await using var allocation = await AllocatedAsync(server);
    using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint!;
    using var cancellation = new CancellationTokenSource(_timeout);

    // RFC 8656 section 11.2: the peer sees the request come from the relayed address, and its
    // answer travels back inside a Data indication.
    var request = new StunMessage(StunMessageType.BindingRequest, StunMessage.GenerateTransactionId(), []);
    var expectedDatagram = request.WriteSigned("secret", StunIntegrityAlgorithm.Sha1AndSha256);
    var answering = Task.Run(
        async () =>
        {
          var received = await peer.ReceiveAsync(cancellation.Token);
          Assert.Equal(server.RelayedEndPoint, received.RemoteEndPoint);
          Assert.Equal(expectedDatagram, received.Buffer);
          var response = new StunMessage(
              StunMessageType.BindingSuccessResponse,
              request.TransactionId,
              [StunAttribute.XorMappedAddress(received.RemoteEndPoint, request.TransactionId.ToArray())]);
          peer.Send(response.WriteSigned("secret", StunIntegrityAlgorithm.Sha1), server.RelayedEndPoint);
        },
        cancellation.Token);

    var response = await allocation.SendRequestAsync(request, "secret", peerEndPoint, cancellation.Token);

    await answering;
    Assert.Equal(StunMessageType.BindingSuccessResponse, response?.MessageType);
    Assert.Contains(server.Requests, raw => FakeTurnServer.MessageTypeOf(raw) == StunMessageType.SendIndication);
    Assert.Contains(peerEndPoint.Address, server.Permissions);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WithoutABoundChannel_ReachesThePeerFromTheRelayedAddress()
  {
    await using var server = new FakeTurnServer();
    server.Start();
    await using var allocation = await AllocatedAsync(server);
    using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint!;
    using var cancellation = new CancellationTokenSource(_timeout);
    await allocation.EnsurePermissionAsync(peerEndPoint, TestContext.Current.CancellationToken);

    allocation.Send([0x16, 0xfe, 0xfd, 1, 2, 3], peerEndPoint);

    var received = await peer.ReceiveAsync(cancellation.Token);
    Assert.Equal(server.RelayedEndPoint, received.RemoteEndPoint);
    Assert.Equal(new byte[] { 0x16, 0xfe, 0xfd, 1, 2, 3 }, received.Buffer);
  }

  private static async Task<TurnAllocation> AllocatedAsync(FakeTurnServer server)
  {
    var allocation = NewAllocation(server);
    using var cancellation = new CancellationTokenSource(_timeout);
    await allocation.AllocateAsync(cancellation.Token);
    return allocation;
  }

  private static TurnAllocation NewAllocation(FakeTurnServer server)
  {
    return new TurnAllocation(new TurnServer(server.EndPoint, "user", "pass"), IPAddress.Loopback);
  }
}
