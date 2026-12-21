using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ControlR.WebRtc.Ice;
using ControlR.WebRtc.Stun;
using ControlR.WebRtc.Tests.Turn;
using ControlR.WebRtc.Turn;

namespace ControlR.WebRtc.Tests.Ice;

// Two full agents on one host complete ICE over the loopback candidates the gatherer only
// binds on request. The LAN pairs coexist; the test only requires that both agents conclude
// with the same nominated pair seen from opposite sides.
public class IceAgentIntegrationTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task AddRemoteCandidates_AfterCompletion_KeepsTheConcludedChecklistClosed()
  {
    // RFC 8445 section 7.2.5.3.4: nomination concludes ICE processing for the component, so a
    // late trickled candidate must not reopen the checklist or re-trigger checks.
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var offerer = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    await using var answerer = new IceAgent(IceRole.Controlled, includeLoopbackCandidates: true);
    await offerer.StartAsync(cancellation.Token);
    await answerer.StartAsync(cancellation.Token);
    answerer.AddRemoteCandidates(offerer.LocalCandidates, offerer.LocalUsernameFragment, offerer.LocalPassword);
    offerer.AddRemoteCandidates(answerer.LocalCandidates, answerer.LocalUsernameFragment, answerer.LocalPassword);
    await IceAgentDiagnostics.WaitForConclusionAsync(offerer, answerer, cancellation.Token);

    using var late = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var lateEndPoint = (IPEndPoint)late.Client.LocalEndPoint!;
    offerer.AddRemoteCandidates(
        [new IceCandidate { Foundation = "late", Priority = 1694498815, Address = IPAddress.Loopback, Port = lateEndPoint.Port, Type = IceCandidateType.Host }],
        answerer.LocalUsernameFragment,
        answerer.LocalPassword);

    await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);

    Assert.Equal(IceChecklistState.Completed, offerer.ChecklistState);
    Assert.Equal(0, late.Available);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task AddRemoteCandidates_AfterThePeerEndedItsCandidates_IgnoresTheLateCandidate()
  {
    // RFC 8838 section 14: after the peer's end-of-candidates indication, a candidate that still
    // arrives belongs to no session in force.
    await using var agent = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    await agent.StartAsync(TestContext.Current.CancellationToken);
    agent.AddRemoteCandidates([], "remoteufrag", "remotepassword");
    agent.EndRemoteCandidates();

    agent.AddRemoteCandidates(
        [new IceCandidate { Foundation = "late", Priority = 1694498815u, Address = IPAddress.Loopback, Port = 54321, Type = IceCandidateType.Host }],
        "remoteufrag",
        "remotepassword");

    Assert.Empty(agent.RemoteCandidates);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task AddRemoteCandidates_WhenNoPairCanEverForm_FaultsCompletionInsteadOfPacingForever()
  {
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var agent = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    await agent.StartAsync(cancellation.Token);

    // A remote candidate whose component no local candidate has leaves the checklist empty.
    var unmatched = new IceCandidate
    {
      Foundation = "1",
      ComponentId = 2,
      Priority = 2130706430u,
      Address = IPAddress.Loopback,
      Port = 54321,
      Type = IceCandidateType.Host,
    };
    agent.AddRemoteCandidates([unmatched], "remoteufrag", "remotepassword");

    await Assert.ThrowsAsync<IceConnectivityFailedException>(() => agent.Completion.WaitAsync(cancellation.Token));
    Assert.Equal(IceChecklistState.Failed, agent.ChecklistState);
  }

  // RFC 8445 section 7.3.1.1: a controlled agent switches to controlling when its tiebreaker is
  // larger than or equal to the ICE-CONTROLLED value and answers 487 retaining its role below it.
  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData(0ul, true)]
  [InlineData(ulong.MaxValue, false)]
  public async Task BindingRequest_WhenControlledAgentHasARoleConflict_RepairsPerTheTiebreakerRule(ulong peerTieBreaker, bool expectSwitch)
  {
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var agent = new IceAgent(IceRole.Controlled, includeLoopbackCandidates: true);
    await agent.StartAsync(cancellation.Token);
    var local = agent.LocalCandidates.First(candidate => IPAddress.IsLoopback(candidate.Address));

    var request = new StunMessage(
        StunMessageType.BindingRequest,
        StunMessage.GenerateTransactionId(),
        [
          StunAttribute.Create(StunAttributeType.Username, $"{agent.LocalUsernameFragment}:probeufrag"),
          StunAttribute.Create(StunAttributeType.Priority, 1862270975u),
          StunAttribute.Create(StunAttributeType.IceControlled, peerTieBreaker),
        ]);
    var datagram = request.WriteSigned(agent.LocalPassword, StunIntegrityAlgorithm.Sha1);
    using var probe = new UdpClient(local.Address.AddressFamily);
    probe.Send(datagram, datagram.Length, new IPEndPoint(local.Address, local.Port));

    var received = await probe.ReceiveAsync(TestContext.Current.CancellationToken);

    Assert.True(StunMessage.TryParse(received.Buffer, agent.LocalPassword, true, out var response, out _));
    if (expectSwitch)
    {
      Assert.True(response.IsSuccessResponse);
      Assert.Equal(IceRole.Controlling, agent.Role);
      return;
    }

    Assert.False(response.IsSuccessResponse);
    Assert.True(response.TryGetErrorCode(out var errorCode));
    Assert.Equal(487, errorCode.Code);
    Assert.Equal(IceRole.Controlled, agent.Role);
  }

  // RFC 8489 section 6.3.1 answers unknown comprehension-required attributes with 420 before
  // the method-usage checks, so the answer comes even without the ICE-required PRIORITY.
  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData(true)]
  [InlineData(false)]
  public async Task BindingRequest_WhenItCarriesAnUnknownComprehensionRequiredAttribute_AnswersWith420(bool includePriority)
  {
    // A server seeing unknown comprehension-required attributes answers 420 listing them, and
    // this agent must also learn and check nothing from it.
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var agent = new IceAgent(IceRole.Controlled, includeLoopbackCandidates: true);
    await agent.StartAsync(cancellation.Token);
    var local = agent.LocalCandidates.First(candidate => IPAddress.IsLoopback(candidate.Address));

    var attributes = new List<StunAttribute>
    {
      StunAttribute.Create(StunAttributeType.Username, $"{agent.LocalUsernameFragment}:probeufrag"),
      StunAttribute.Create(0x002E, "opaque"),
    };
    if (includePriority)
    {
      attributes.Add(StunAttribute.Create(StunAttributeType.Priority, 1862270975u));
    }

    var request = new StunMessage(StunMessageType.BindingRequest, StunMessage.GenerateTransactionId(), attributes);
    var datagram = request.WriteSigned(agent.LocalPassword, StunIntegrityAlgorithm.Sha1);
    using var probe = new UdpClient(local.Address.AddressFamily);
    probe.Send(datagram, datagram.Length, new IPEndPoint(local.Address, local.Port));

    var received = await probe.ReceiveAsync(TestContext.Current.CancellationToken);

    Assert.True(StunMessage.TryParse(received.Buffer, agent.LocalPassword, true, out var response, out _));
    Assert.True(response.TryGetErrorCode(out var errorCode));
    Assert.Equal(420, errorCode.Code);
    Assert.True(response.TryGetAttribute(StunAttributeType.UnknownAttributes, out var unknown));
    Assert.Equal(0x002E, BinaryPrimitives.ReadUInt16BigEndian(unknown.PaddedValue.Span[..unknown.Length]));
    await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
    Assert.Empty(agent.RemoteCandidates);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task BindingRequest_WhenSignedWithSha256_TheAnswerCarriesTheSameIntegrityAttribute()
  {
    // RFC 8489 section 9.1.3: a response to a request carrying MESSAGE-INTEGRITY-SHA256 carries
    // that attribute, no MESSAGE-INTEGRITY, and no USERNAME.
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var agent = new IceAgent(IceRole.Controlled, includeLoopbackCandidates: true);
    await agent.StartAsync(cancellation.Token);
    var local = agent.LocalCandidates.First(candidate => IPAddress.IsLoopback(candidate.Address));

    var request = new StunMessage(
        StunMessageType.BindingRequest,
        StunMessage.GenerateTransactionId(),
        [
          StunAttribute.Create(StunAttributeType.Username, $"{agent.LocalUsernameFragment}:probeufrag"),
          StunAttribute.Create(StunAttributeType.Priority, 1862270975u),
        ]);
    var datagram = request.WriteSigned(agent.LocalPassword, StunIntegrityAlgorithm.Sha256);
    using var probe = new UdpClient(local.Address.AddressFamily);
    probe.Send(datagram, datagram.Length, new IPEndPoint(local.Address, local.Port));

    var received = await probe.ReceiveAsync(TestContext.Current.CancellationToken);

    Assert.True(StunMessage.TryParse(received.Buffer, agent.LocalPassword, true, out var response, out _));
    Assert.True(response.IsSuccessResponse);
    Assert.True(response.Contains(StunAttributeType.MessageIntegritySha256));
    Assert.False(response.Contains(StunAttributeType.MessageIntegrity));
    Assert.False(response.Contains(StunAttributeType.Username));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Checklist_WhenControlledAgentAwaitsNomination_StaysRunning()
  {
    // RFC 8445 section 7.2.5.4 leaves an all-terminal checklist Running while a nomination is
    // outstanding, so the pacing loop must not conclude it.
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    const string remotePassword = "peerpassword0123456789ab";
    using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint!;
    await using var agent = new IceAgent(IceRole.Controlled, includeLoopbackCandidates: true);

    // A dumb responder signs success answers with the peer password and never sends
    // USE-CANDIDATE, so nomination can never arrive.
    var responder = Task.Run(async () =>
    {
      try
      {
        while (true)
        {
          var received = await peer.ReceiveAsync(TestContext.Current.CancellationToken);
          if (!StunMessage.TryParse(received.Buffer, remotePassword, true, out var request, out _) || !request.IsRequest)
          {
            continue;
          }

          var response = new StunMessage(
              StunMessageType.BindingSuccessResponse,
              request.TransactionId,
              [StunAttribute.XorMappedAddress(received.RemoteEndPoint, request.TransactionId.Span)]);
          await peer.SendAsync(response.WriteSigned(remotePassword, StunIntegrityAlgorithm.Sha1), received.RemoteEndPoint, TestContext.Current.CancellationToken);
        }
      }
      catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
      {
      }
    }, TestContext.Current.CancellationToken);

    await agent.StartAsync(cancellation.Token);
    agent.AddRemoteCandidates(
        [new IceCandidate { Foundation = "1", Priority = 2130706431, Address = IPAddress.Loopback, Port = peerEndPoint.Port, Type = IceCandidateType.Host }],
        "peerfrag",
        remotePassword);

    for (var tick = 0; tick < 500 && agent.ValidPairs.Count == 0; tick++)
    {
      await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
    }

    Assert.NotEmpty(agent.ValidPairs);

    await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
    Assert.Equal(IceChecklistState.Running, agent.ChecklistState);
    Assert.False(agent.Completion.IsCompleted);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Nomination_WhenNoOtherValidPairRemains_FailsTheSession()
  {
    // With no valid pair left to nominate, the checklist fails instead of pacing forever.
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    const string remotePassword = "peerpassword0123456789ab";
    using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint!;
    await using var agent = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);

    // The peer answers the ordinary check and refuses the nomination.
    var responder = Task.Run(async () =>
    {
      try
      {
        while (true)
        {
          var received = await peer.ReceiveAsync(TestContext.Current.CancellationToken);
          if (!StunMessage.TryParse(received.Buffer, remotePassword, true, out var request, out _) || !request.IsRequest)
          {
            continue;
          }

          var response = request.Contains(StunAttributeType.UseCandidate)
              ? new StunMessage(
                  StunMessageType.BindingErrorResponse,
                  request.TransactionId,
                  [StunAttribute.ErrorCode(400, "Bad Request")])
              : new StunMessage(
                  StunMessageType.BindingSuccessResponse,
                  request.TransactionId,
                  [StunAttribute.XorMappedAddress(received.RemoteEndPoint, request.TransactionId.Span)]);
          await peer.SendAsync(response.WriteSigned(remotePassword, StunIntegrityAlgorithm.Sha1), received.RemoteEndPoint, TestContext.Current.CancellationToken);
        }
      }
      catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
      {
      }
    }, TestContext.Current.CancellationToken);

    await agent.StartAsync(cancellation.Token);
    agent.AddRemoteCandidates(
        [new IceCandidate { Foundation = "1", Priority = 2130706431, Address = IPAddress.Loopback, Port = peerEndPoint.Port, Type = IceCandidateType.Host }],
        "peerfrag",
        remotePassword);

    await Assert.ThrowsAsync<IceConnectivityFailedException>(() => agent.Completion.WaitAsync(cancellation.Token));
    Assert.Equal(IceChecklistState.Failed, agent.ChecklistState);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Nomination_WhenTheChosenPairsCheckFails_NominatesTheNextValidPair()
  {
    // RFC 8445 section 8.1.1 leaves the controlling agent's choice of pair to local optimization,
    // so a nomination the peer refuses moves to the next valid pair instead of failing the session.
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    const string remotePassword = "peerpassword0123456789ab";
    using var chosenPeer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    using var nextPeer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var chosenEndPoint = (IPEndPoint)chosenPeer.Client.LocalEndPoint!;
    var nextEndPoint = (IPEndPoint)nextPeer.Client.LocalEndPoint!;
    var nextValidated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var refusedNominations = 0;
    await using var agent = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);

    // The higher-priority peer refuses the nomination, but only once the lower-priority pair is
    // valid, because the triggered nomination check runs before that pair's ordinary check.
    var chosenResponder = Task.Run(async () =>
    {
      try
      {
        while (true)
        {
          var received = await chosenPeer.ReceiveAsync(TestContext.Current.CancellationToken);
          if (!StunMessage.TryParse(received.Buffer, remotePassword, true, out var request, out _) || !request.IsRequest)
          {
            continue;
          }

          StunMessage response;
          if (request.Contains(StunAttributeType.UseCandidate))
          {
            Interlocked.Increment(ref refusedNominations);
            await nextValidated.Task.WaitAsync(TestContext.Current.CancellationToken);
            response = new StunMessage(
                StunMessageType.BindingErrorResponse,
                request.TransactionId,
                [StunAttribute.ErrorCode(400, "Bad Request")]);
          }
          else
          {
            response = new StunMessage(
                StunMessageType.BindingSuccessResponse,
                request.TransactionId,
                [StunAttribute.XorMappedAddress(received.RemoteEndPoint, request.TransactionId.Span)]);
          }

          await chosenPeer.SendAsync(response.WriteSigned(remotePassword, StunIntegrityAlgorithm.Sha1), received.RemoteEndPoint, TestContext.Current.CancellationToken);
        }
      }
      catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
      {
      }
    }, TestContext.Current.CancellationToken);

    var nextResponder = Task.Run(async () =>
    {
      try
      {
        while (true)
        {
          var received = await nextPeer.ReceiveAsync(TestContext.Current.CancellationToken);
          if (!StunMessage.TryParse(received.Buffer, remotePassword, true, out var request, out _) || !request.IsRequest)
          {
            continue;
          }

          var response = new StunMessage(
              StunMessageType.BindingSuccessResponse,
              request.TransactionId,
              [StunAttribute.XorMappedAddress(received.RemoteEndPoint, request.TransactionId.Span)]);
          await nextPeer.SendAsync(response.WriteSigned(remotePassword, StunIntegrityAlgorithm.Sha1), received.RemoteEndPoint, TestContext.Current.CancellationToken);
          nextValidated.TrySetResult();
        }
      }
      catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
      {
      }
    }, TestContext.Current.CancellationToken);

    await agent.StartAsync(cancellation.Token);
    agent.AddRemoteCandidates(
        [
          new IceCandidate { Foundation = "1", Priority = 2130706431, Address = IPAddress.Loopback, Port = chosenEndPoint.Port, Type = IceCandidateType.Host },
          new IceCandidate { Foundation = "2", Priority = 2130706430, Address = IPAddress.Loopback, Port = nextEndPoint.Port, Type = IceCandidateType.Host },
        ],
        "peerfrag",
        remotePassword);

    var selected = await agent.Completion.WaitAsync(cancellation.Token);

    Assert.Equal(nextEndPoint.Port, selected.Remote.EndPoint.Port);
    Assert.True(selected.Nominated);
    Assert.Equal(IceChecklistState.Completed, agent.ChecklistState);
    Assert.True(Volatile.Read(ref refusedNominations) >= 1);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task PairSelected_FiresOnceEvenWhenThePeerKeepsCheckingAfterCompletion()
  {
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var offerer = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    await using var answerer = new IceAgent(IceRole.Controlled, includeLoopbackCandidates: true);
    var selections = 0;
    var firstSelection = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    answerer.PairSelected += _ =>
    {
      selections++;
      firstSelection.TrySetResult();
    };

    await offerer.StartAsync(cancellation.Token);
    await answerer.StartAsync(cancellation.Token);
    answerer.AddRemoteCandidates(offerer.LocalCandidates, offerer.LocalUsernameFragment, offerer.LocalPassword);
    offerer.AddRemoteCandidates(answerer.LocalCandidates, answerer.LocalUsernameFragment, answerer.LocalPassword);

    var answererPair = await answerer.Completion.WaitAsync(cancellation.Token);
    await offerer.Completion.WaitAsync(cancellation.Token);

    // The event is dispatched after the completion source is set, so wait for it explicitly.
    await firstSelection.Task.WaitAsync(cancellation.Token);
    Assert.Equal(1, selections);

    // Five signed checks from a socket the agent never learned. After conclusion inbound checks
    // are still answered, but they must not re-fire the selection event.
    var request = new StunMessage(
        StunMessageType.BindingRequest,
        StunMessage.GenerateTransactionId(),
        [
          StunAttribute.Create(StunAttributeType.Username, $"{answerer.LocalUsernameFragment}:probeufrag"),
          StunAttribute.Create(StunAttributeType.Priority, 1862270975u),
        ]);
    var datagram = request.WriteSigned(answerer.LocalPassword, StunIntegrityAlgorithm.Sha1);
    using var thirdSocket = new UdpClient(answererPair.Local.EndPoint.AddressFamily);
    for (var attempt = 0; attempt < 5; attempt++)
    {
      thirdSocket.Send(datagram, datagram.Length, answererPair.Local.EndPoint);
    }

    await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
    Assert.Equal(1, selections);
  }

  // RFC 8445 section 6.1.2.2 forms pairs only within one address family, so a success response
  // whose XOR-MAPPED-ADDRESS is of the other family yields no valid pair and the check must fail
  // instead of escaping the fire-and-forget check task with the pair In Progress forever.
  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task PerformCheck_WhenTheResponseMapsToTheOtherFamily_FailsTheCheckAndTheSession()
  {
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    const string remotePassword = "peerpassword0123456789ab";
    using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint!;
    var answered = 0;
    await using var agent = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);

    // A broken peer answers every check with a valid signature but an IPv6 mapped address while
    // the only pair under check is IPv4 loopback.
    var responder = Task.Run(async () =>
    {
      try
      {
        while (true)
        {
          var received = await peer.ReceiveAsync(TestContext.Current.CancellationToken);
          if (!StunMessage.TryParse(received.Buffer, remotePassword, true, out var request, out _) || !request.IsRequest)
          {
            continue;
          }

          Interlocked.Increment(ref answered);
          var response = new StunMessage(
              StunMessageType.BindingSuccessResponse,
              request.TransactionId,
              [StunAttribute.XorMappedAddress(new IPEndPoint(IPAddress.Parse("2001:db8::1"), 4444), request.TransactionId.Span)]);
          await peer.SendAsync(response.WriteSigned(remotePassword, StunIntegrityAlgorithm.Sha1AndSha256), received.RemoteEndPoint, TestContext.Current.CancellationToken);
        }
      }
      catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
      {
      }
    }, TestContext.Current.CancellationToken);

    await agent.StartAsync(cancellation.Token);
    agent.AddRemoteCandidates(
        [new IceCandidate { Foundation = "1", Priority = 2130706431, Address = IPAddress.Loopback, Port = peerEndPoint.Port, Type = IceCandidateType.Host }],
        "peerfrag",
        remotePassword);

    await Assert.ThrowsAsync<IceConnectivityFailedException>(() => agent.Completion.WaitAsync(cancellation.Token));
    Assert.Equal(IceChecklistState.Failed, agent.ChecklistState);
    Assert.True(Volatile.Read(ref answered) >= 1);

    // The rejected response must not leave a peer-reflexive local candidate behind either.
    Assert.DoesNotContain(agent.LocalCandidates, candidate => candidate.Type == IceCandidateType.PeerReflexive);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RoleConflict_WhenControllingRoleIsLost_TheControlledAgentNeverSelfNominates()
  {
    // RFC 8445 section 7.2.5.3.4: only the controlling agent nominates through its own
    // checks, so checks retried after a 487-driven switch to the controlled role must not
    // conclude the session.
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    const string remotePassword = "peerpassword0123456789ab";
    using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint!;
    await using var agent = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);

    // The peer refuses every nomination with a 487 and answers ordinary checks with success,
    // so the agent can only conclude by nominating from its own side.
    var responder = Task.Run(async () =>
    {
      try
      {
        while (true)
        {
          var received = await peer.ReceiveAsync(TestContext.Current.CancellationToken);
          if (!StunMessage.TryParse(received.Buffer, remotePassword, true, out var request, out _) || !request.IsRequest)
          {
            continue;
          }

          var response = request.Contains(StunAttributeType.UseCandidate)
              ? new StunMessage(
                  StunMessageType.BindingErrorResponse,
                  request.TransactionId,
                  [StunAttribute.ErrorCode(487, "Role Conflict")])
              : new StunMessage(
                  StunMessageType.BindingSuccessResponse,
                  request.TransactionId,
                  [StunAttribute.XorMappedAddress(received.RemoteEndPoint, request.TransactionId.Span)]);
          await peer.SendAsync(response.WriteSigned(remotePassword, StunIntegrityAlgorithm.Sha1), received.RemoteEndPoint, TestContext.Current.CancellationToken);
        }
      }
      catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
      {
      }
    }, TestContext.Current.CancellationToken);

    await agent.StartAsync(cancellation.Token);
    agent.AddRemoteCandidates(
        [new IceCandidate { Foundation = "1", Priority = 2130706431, Address = IPAddress.Loopback, Port = peerEndPoint.Port, Type = IceCandidateType.Host }],
        "peerfrag",
        remotePassword);

    for (var tick = 0; tick < 500 && agent.Role == IceRole.Controlling; tick++)
    {
      await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
    }

    Assert.Equal(IceRole.Controlled, agent.Role);

    await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);

    Assert.False(agent.Completion.IsCompleted);
    Assert.Equal(IceChecklistState.Running, agent.ChecklistState);
    Assert.All(agent.ValidPairs, pair => Assert.False(pair.Nominated));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task StartAsync_WhenGatheringTimeoutIsNotPositive_Throws()
  {
    Assert.Throws<ArgumentOutOfRangeException>(() => new IceAgent(IceRole.Controlling, gatheringTimeout: TimeSpan.Zero));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task StartAsync_WhenTheStunServerStaysSilent_EndsGatheringAtTheCapWithTheHostCandidates()
  {
    // RFC 8445 sets no gathering cap, so without one a silent server holds gathering for about
    // forty seconds under the retransmission budget of RFC 8489 section 6.2.1. A bound socket
    // nobody reads from answers nothing and draws no ICMP error.
    using var silentServer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var serverEndPoint = (IPEndPoint)silentServer.Client.LocalEndPoint!;
    await using var agent = new IceAgent(
        IceRole.Controlling,
        serverEndPoint,
        includeLoopbackCandidates: true,
        gatheringTimeout: TimeSpan.FromSeconds(1));
    var gatheringEnded = 0;
    agent.LocalGatheringCompleted += () => Interlocked.Increment(ref gatheringEnded);
    var elapsed = Stopwatch.StartNew();

    await agent.StartAsync(TestContext.Current.CancellationToken);

    Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(10), $"Gathering took {elapsed.Elapsed}.");
    Assert.Equal(1, gatheringEnded);
    Assert.NotEmpty(agent.LocalCandidates);
    Assert.All(agent.LocalCandidates, candidate => Assert.Equal(IceCandidateType.Host, candidate.Type));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task StartAsync_WithATurnServer_GathersOneRelayedCandidateAndAnswersACheckThroughIt()
  {
    // RFC 8445 section 5.1.1.2: a relayed candidate is the relayed address of the allocation,
    // and section 7.3.1.2 gives a request that arrives through it the peer address the relay saw.
    await using var turn = new FakeTurnServer();
    turn.Start();
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var agent = new IceAgent(
        IceRole.Controlled,
        includeLoopbackCandidates: true,
        turnServers: [new TurnServer(turn.EndPoint, "user", "pass")]);
    var relayedCandidates = 0;
    agent.LocalCandidateDiscovered += candidate =>
    {
      if (candidate.Type == IceCandidateType.Relay)
      {
        Interlocked.Increment(ref relayedCandidates);
      }
    };
    await agent.StartAsync(cancellation.Token);

    // One allocation per host address of the server's family, each with its own relayed address
    // and its own local preference. RFC 8445 sections 5.1.1.2 and 5.1.2.2.
    var hostCount = agent.LocalCandidates.Count(candidate => candidate.Type == IceCandidateType.Host && candidate.Address.AddressFamily == turn.EndPoint.AddressFamily);
    var relayCandidates = agent.LocalCandidates.Where(candidate => candidate.Type == IceCandidateType.Relay).ToArray();
    Assert.Equal(hostCount, relayCandidates.Length);
    Assert.Equal(relayCandidates.Length, relayedCandidates);
    Assert.Equal(relayCandidates.Length, relayCandidates.Select(static candidate => candidate.EndPoint).Distinct().Count());
    Assert.Equal(relayCandidates.Length, relayCandidates.Select(static candidate => candidate.Priority).Distinct().Count());
    Assert.Contains(relayCandidates, candidate => candidate.Priority == IceCandidate.ComputePriority(IceCandidateType.Relay, IceCandidateGatherer.DefaultLocalPreference, 1));
    var relay = relayCandidates.Single(candidate => candidate.RelatedAddress is not null && IPAddress.IsLoopback(candidate.RelatedAddress));

    using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint!;
    var permitted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    turn.Request += (message, _) =>
    {
      if (message.MessageType == StunMessageType.CreatePermissionRequest)
      {
        permitted.TrySetResult(true);
      }
    };

    agent.AddRemoteCandidates(
        [new IceCandidate { Foundation = "peer", Priority = 1694498815u, Address = IPAddress.Loopback, Port = peerEndPoint.Port, Type = IceCandidateType.Host }],
        "remoteufrag",
        "remotepassword");
    await permitted.Task.WaitAsync(cancellation.Token);

    var request = new StunMessage(
        StunMessageType.BindingRequest,
        StunMessage.GenerateTransactionId(),
        [
          StunAttribute.Create(StunAttributeType.Username, $"{agent.LocalUsernameFragment}:remoteufrag"),
          StunAttribute.Create(StunAttributeType.Priority, 1862270975u),
          StunAttribute.Create(StunAttributeType.IceControlling, 1ul),
        ]);
    peer.Send(request.WriteSigned(agent.LocalPassword, StunIntegrityAlgorithm.Sha1), relay.EndPoint);

    // The agent is also running its own connectivity checks against this peer, so the first
    // datagrams may be those checks. Skip them and wait for the answer to this request.
    UdpReceiveResult answer = default;
    StunMessage response = null!;
    while (true)
    {
      answer = await peer.ReceiveAsync(cancellation.Token);
      if (StunMessage.TryParse(answer.Buffer, agent.LocalPassword, true, out var parsed, out _)
          && parsed.MessageType == StunMessageType.BindingSuccessResponse
          && parsed.TransactionId.Span.SequenceEqual(request.TransactionId.Span))
      {
        response = parsed;
        break;
      }
    }

    Assert.Equal(relay.EndPoint, answer.RemoteEndPoint);
    Assert.Equal(StunMessageType.BindingSuccessResponse, response.MessageType);
    Assert.True(response.TryGetEndpoint(StunAttributeType.XorMappedAddress, out var mapped));
    Assert.Equal(peerEndPoint, mapped);
    Assert.Contains(agent.RemoteCandidates, candidate => candidate.EndPoint.Equals(peerEndPoint));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task TwoAgents_ConcludeWithTheSameNominatedPair()
  {
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var offerer = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    await using var answerer = new IceAgent(IceRole.Controlled, includeLoopbackCandidates: true);

    await offerer.StartAsync(cancellation.Token);
    await answerer.StartAsync(cancellation.Token);

    answerer.AddRemoteCandidates(offerer.LocalCandidates, offerer.LocalUsernameFragment, offerer.LocalPassword);
    offerer.AddRemoteCandidates(answerer.LocalCandidates, answerer.LocalUsernameFragment, answerer.LocalPassword);

    var offererPair = await offerer.Completion.WaitAsync(cancellation.Token);
    var answererPair = await answerer.Completion.WaitAsync(cancellation.Token);

    Assert.Equal(IceChecklistState.Completed, offerer.ChecklistState);
    Assert.Equal(IceChecklistState.Completed, answerer.ChecklistState);
    Assert.True(offererPair.Nominated);
    Assert.True(answererPair.Nominated);
    Assert.Equal(offererPair.Local.EndPoint, answererPair.Remote.EndPoint);
    Assert.Equal(offererPair.Remote.EndPoint, answererPair.Local.EndPoint);
    Assert.Equal(IceCandidateType.Host, offererPair.Local.Type);
    Assert.Equal(IceCandidateType.Host, offererPair.Remote.Type);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task TwoAgents_WhenBothConveyTheEndOfTheirCandidates_StillConclude()
  {
    // RFC 8838 section 14: the indication only closes the candidate list. Pair nomination proceeds as before.
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var offerer = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    await using var answerer = new IceAgent(IceRole.Controlled, includeLoopbackCandidates: true);
    await offerer.StartAsync(cancellation.Token);
    await answerer.StartAsync(cancellation.Token);

    answerer.AddRemoteCandidates(offerer.LocalCandidates, offerer.LocalUsernameFragment, offerer.LocalPassword);
    answerer.EndRemoteCandidates();
    offerer.AddRemoteCandidates(answerer.LocalCandidates, answerer.LocalUsernameFragment, answerer.LocalPassword);
    offerer.EndRemoteCandidates();

    await IceAgentDiagnostics.WaitForConclusionAsync(offerer, answerer, cancellation.Token);
    Assert.NotNull(offerer.SelectedPair);
    Assert.NotNull(answerer.SelectedPair);
  }
}
