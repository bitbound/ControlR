using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using ControlR.WebRtc.Dtls;
using ControlR.WebRtc.Stun;
using ControlR.WebRtc.Turn;

namespace ControlR.WebRtc.Ice;

// Drives connectivity checks with one peer per RFC 8445: gathers host, server-reflexive, and
// relayed candidates over UDP, answers inbound checks, schedules checks on Ta, nominates a pair,
// keeps NAT bindings alive, and conveys candidates as they come for a trickling peer (RFC 8838).
public sealed class IceAgent : IAsyncDisposable
{
  // RFC 8839 section 5.1 ICE-CHAR subset for the generated short-term credentials.
  private const string CredentialAlphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+/";
  private const int LocalPasswordLength = 24;
  private const int LocalUsernameFragmentLength = 8;

  // RFC 8445 section 11 Tr of 15 seconds and section 14.2 default Ta of 50 ms.
  // The gathering cap is this stack's own, since RFC 8445 sets none. A silent server would
  // otherwise hold gathering for about forty seconds.
  private static readonly TimeSpan _defaultGatheringTimeout = TimeSpan.FromSeconds(5);
  private static readonly TimeSpan _defaultKeepaliveInterval = TimeSpan.FromSeconds(15);
  private static readonly TimeSpan _defaultPacingInterval = TimeSpan.FromMilliseconds(50);

  private readonly List<TurnAllocation> _allocations = [];
  private readonly Dictionary<IPEndPoint, TurnAllocation> _allocationsByRelayed = [];
  private readonly CancellationTokenSource _closed = new();
  private readonly TaskCompletionSource<IceCandidatePair> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
  private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
  private readonly object _gate = new();
  private readonly List<GatheredHostCandidate> _hosts = [];
  private readonly Dictionary<IPEndPoint, GatheredHostCandidate> _hostsByBase = [];
  private readonly bool _includeLoopbackCandidates;
  private readonly List<IceCandidate> _localCandidates = [];
  private readonly HashSet<IceCandidatePair> _nominationTargets = new(ReferenceEqualityComparer.Instance);
  private readonly int _pairCountLimit;
  private readonly Dictionary<IceCandidatePair, byte[]> _pendingChecks = new(ReferenceEqualityComparer.Instance);
  private readonly List<IceCandidate> _remoteCandidates = [];
  private readonly IPEndPoint? _stunServer;
  private readonly IReadOnlyList<TurnServer> _turnServers;

  private IceChecklist _checklist;
  private int _disposed;
  private bool _nominatedOnce;
  private bool _nominatedSucceeded;
  private Task? _pacingLoop;
  private bool _remoteCredentialsSupplied;
  private bool _remoteGatheringCompleted;
  private string? _remotePassword;
  private string? _remoteUsernameFragment;
  private IceCandidatePair? _selectedPair;
  private int _started;
  private ulong _tieBreaker;

  public IceAgent(
      IceRole role,
      IPEndPoint? stunServer = null,
      bool includeLoopbackCandidates = false,
      TimeSpan? pacingInterval = null,
      TimeSpan? keepaliveInterval = null,
      Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
      int pairCountLimit = IceChecklist.DefaultPairCountLimit,
      IReadOnlyList<TurnServer>? turnServers = null,
      TimeSpan? gatheringTimeout = null)
  {
    Role = role;
    _stunServer = stunServer;
    _includeLoopbackCandidates = includeLoopbackCandidates;
    _turnServers = turnServers ?? [];
    GatheringTimeout = gatheringTimeout ?? _defaultGatheringTimeout;
    PacingInterval = pacingInterval ?? _defaultPacingInterval;
    KeepaliveInterval = keepaliveInterval ?? _defaultKeepaliveInterval;
    // RFC 8445 section 11 forbids a Tr below 15 seconds and section 14.2 forbids checks sent
    // more often than once every 5 ms.
    ArgumentOutOfRangeException.ThrowIfLessThan(PacingInterval, TimeSpan.FromMilliseconds(5));
    ArgumentOutOfRangeException.ThrowIfLessThan(KeepaliveInterval, TimeSpan.FromSeconds(15));
    ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(GatheringTimeout, TimeSpan.Zero);
    _delayAsync = delayAsync ?? Task.Delay;
    _pairCountLimit = pairCountLimit;
    _checklist = new IceChecklist(pairCountLimit);
    LocalUsernameFragment = GenerateCredential(LocalUsernameFragmentLength);
    LocalPassword = GenerateCredential(LocalPasswordLength);
    _tieBreaker = NextTieBreaker();
  }

  // Fires for each local candidate as gathering produces it, the trickle of the RFC 8839
  // candidate exchange.
  public event Action<IceCandidate>? LocalCandidateDiscovered;

  // Fires once gathering has finished or its cap has run out, the moment to convey the
  // end-of-candidates indication of RFC 8838 section 13.
  public event Action? LocalGatheringCompleted;

  // Fires when an inbound request arrives from an address that is not a known remote candidate,
  // the peer-reflexive learning of RFC 8445 section 7.3.1.3.
  public event Action<IceCandidate>? RemoteCandidateLearned;

  // Fires once when the checklist completes with a nominated pair.
  public event Action<IceCandidatePair>? PairSelected;

  public IceChecklistState ChecklistState
  {
    get
    {
      lock (_gate)
      {
        return _checklist.State;
      }
    }
  }
  public Task<IceCandidatePair> Completion => _completion.Task;
  public TimeSpan GatheringTimeout { get; }
  public TimeSpan KeepaliveInterval { get; }
  public IReadOnlyList<IceCandidate> LocalCandidates
  {
    get
    {
      lock (_gate)
      {
        return [.. _localCandidates];
      }
    }
  }
  public string LocalPassword { get; }
  public string LocalUsernameFragment { get; }
  public TimeSpan PacingInterval { get; }
  public IReadOnlyList<IceCandidate> RemoteCandidates
  {
    get
    {
      lock (_gate)
      {
        return [.. _remoteCandidates];
      }
    }
  }
  public IceRole Role { get; private set; }
  public IceCandidatePair? SelectedPair => _selectedPair;
  public IReadOnlyList<IceCandidatePair> ValidPairs
  {
    get
    {
      lock (_gate)
      {
        return [.. _checklist.ValidPairs];
      }
    }
  }

  // True once the peer's end-of-candidates indication has been recorded, whether by
  // EndRemoteCandidates or never at all. Exposed for the facade's tests.
  internal bool RemoteGatheringCompleted
  {
    get
    {
      lock (_gate)
      {
        return _remoteGatheringCompleted;
      }
    }
  }

  // Supplies the peer's session credentials and candidate list. Rebuilds the checklist so the
  // RFC 8445 section 6.1.2 steps run again over the updated candidates.
  public void AddRemoteCandidates(IEnumerable<IceCandidate> candidates, string remoteUsernameFragment, string remotePassword)
  {
    ArgumentNullException.ThrowIfNull(candidates);
    ArgumentNullException.ThrowIfNull(remoteUsernameFragment);
    ArgumentNullException.ThrowIfNull(remotePassword);
    var added = new List<IceCandidate>();
    TurnAllocation[] allocations = [];
    lock (_gate)
    {
      if (_remoteGatheringCompleted)
      {
        // RFC 8838 section 14: after the peer's end-of-candidates indication, a candidate that
        // still arrives belongs to no session in force and is ignored.
        return;
      }

      _remoteUsernameFragment = remoteUsernameFragment;
      _remotePassword = remotePassword;
      _remoteCredentialsSupplied = true;
      foreach (var candidate in candidates)
      {
        if (_remoteCandidates.Count >= _pairCountLimit)
        {
          // The signaled list gets the same budget as learned candidates, so a flooding peer cannot grow the tables.
          break;
        }

        // A peer-reflexive candidate learned from an inbound request is superseded by the
        // signaled candidate for the same transport address. RFC 8445 section 7.3.1.3.
        _remoteCandidates.RemoveAll(learned => learned.Type == IceCandidateType.PeerReflexive
            && learned.EndPoint.Equals(candidate.EndPoint) && learned.ComponentId == candidate.ComponentId);
        if (!_remoteCandidates.Any(existing => existing.EndPoint.Equals(candidate.EndPoint) && existing.ComponentId == candidate.ComponentId))
        {
          _remoteCandidates.Add(candidate);
          added.Add(candidate);
        }
      }

      // StartAsync adds to _allocations as gathering produces them, so the live list is copied
      // here rather than enumerated after the gate is released.
      allocations = [.. _allocations];

      // Section 7.2.5.3.4: once a component is nominated its ICE processing is concluded, so a
      // late trickled candidate must not reopen the checklist and re-trigger checks.
      if (_selectedPair is null)
      {
        RebuildChecklist();
      }
    }

    // RFC 8445 section 7.2.1: a relay forwards nothing from a peer until a permission exists
    // for its address, so each new address of the relayed family is permitted before any check
    // asks for it.
    foreach (var allocation in allocations)
    {
      var relayedFamily = allocation.RelayedEndPoint?.AddressFamily;
      foreach (var address in added.Select(static candidate => candidate.Address).Where(address => address.AddressFamily == relayedFamily).Distinct())
      {
        _ = PermitAsync(allocation, address);
      }
    }
  }

  public async ValueTask DisposeAsync()
  {
    if (Interlocked.Exchange(ref _disposed, 1) != 0)
    {
      return;
    }

    _closed.Cancel();
    TurnAllocation[] allocations;
    GatheredHostCandidate[] hosts;
    lock (_gate)
    {
      allocations = [.. _allocations];
      hosts = [.. _hosts];
    }

    foreach (var allocation in allocations)
    {
      await allocation.DisposeAsync().ConfigureAwait(false);
    }

    foreach (var host in hosts)
    {
      await host.Transport.DisposeAsync().ConfigureAwait(false);
    }

    if (_pacingLoop is not null)
    {
      try
      {
        await _pacingLoop.ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
      }
    }

    _completion.TrySetCanceled(_closed.Token);
    _closed.Dispose();
  }

  // Records the peer's end-of-candidates indication. RFC 8838 section 14: no candidate can
  // arrive for the session after it, so a checklist whose visible candidates formed no pair
  // has failed at once. An agent handed no candidates at all, because a caller filtered every
  // signaled one, can still conclude through peer-reflexive learning of section 7.3.1.3, so it
  // keeps waiting for inbound checks.
  public void EndRemoteCandidates()
  {
    lock (_gate)
    {
      _remoteGatheringCompleted = true;
      if (_selectedPair is null
          && _remoteCredentialsSupplied
          && _remoteCandidates.Count > 0
          && _checklist.Pairs.Count == 0)
      {
        _checklist.Fail();
        _completion.TrySetException(new IceConnectivityFailedException());
      }
    }
  }

  // Returns the selected pair's socket as a datagram channel to the peer, or null until a pair
  // is selected.
  public IDtlsDatagramTransport? OpenSelectedPair()
  {
    lock (_gate)
    {
      ObjectDisposedException.ThrowIf(_disposed != 0, this);
      if (_selectedPair is null || !TryResolveTransport(_selectedPair.Local, out var transport) || transport is null)
      {
        return null;
      }

      var remote = _selectedPair.Remote.EndPoint;
      if (transport is TurnAllocation allocation)
      {
        // RFC 8445 section 11 recommends a channel once ICE completes, and RFC 8656 section 12.5
        // lets the server then send ChannelData instead of Data indications.
        _ = BindChannelAsync(allocation, remote);
      }

      return new IcePairDatagramTransport(transport, remote);
    }
  }

  // RFC 8445 section 7.1.2: connectivity checks authenticate with the peer's ICE credentials,
  // which the applied description carries even when every signaled candidate was filtered
  // before reaching this agent.
  public void SetRemoteCredentials(string remoteUsernameFragment, string remotePassword)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(remoteUsernameFragment);
    ArgumentException.ThrowIfNullOrWhiteSpace(remotePassword);

    lock (_gate)
    {
      _remoteUsernameFragment = remoteUsernameFragment;
      _remotePassword = remotePassword;
      _remoteCredentialsSupplied = true;
    }
  }

  // Gathers host, server-reflexive, and relayed candidates, wires each transport to answer
  // inbound checks, and starts the Ta-paced check loop. Gathering ends at the cap even if a
  // server stays silent.
  public async Task StartAsync(CancellationToken cancellationToken = default)
  {
    ObjectDisposedException.ThrowIf(_disposed != 0, this);
    if (Interlocked.Exchange(ref _started, 1) != 0)
    {
      throw new InvalidOperationException("The agent is already started.");
    }

    foreach (var host in IceCandidateGatherer.GatherHostCandidates(_includeLoopbackCandidates))
    {
      host.Transport.RequestVerificationPassword = LocalPassword;
      var captured = host;
      host.Transport.RequestReceived += (message, remote) => OnBindingRequest(message, remote, captured.Transport, captured.Candidate);
      lock (_gate)
      {
        _hosts.Add(host);
        _hostsByBase[host.Candidate.EndPoint] = host;
        _localCandidates.Add(host.Candidate);
      }

      Raise(LocalCandidateDiscovered, host.Candidate);
    }

    // RFC 8445 sets no gathering cap. RFC 8838 section 13 lets an agent convey the end of its
    // candidates once gathering has gone on too long, so one deadline bounds every server.
    using var gathering = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    gathering.CancelAfter(GatheringTimeout);

    if (_stunServer is not null)
    {
      var gathered = await Task.WhenAll(_hosts.Select((host, index) => IceCandidateGatherer.GatherServerReflexiveAsync(host, _stunServer, gathering.Token, (ushort)(IceCandidateGatherer.DefaultLocalPreference - index)))).ConfigureAwait(false);
      foreach (var candidate in gathered)
      {
        if (candidate is null)
        {
          continue;
        }

        if (AddLocalCandidate(candidate))
        {
          Raise(LocalCandidateDiscovered, candidate);
        }
      }
    }

    // One allocation per TURN server and host address of its family, each on its own socket
    // from the same base the server-reflexive lookup used.
    foreach (var server in _turnServers)
    {
      // The gatherer turns a cancelled token into a miss, so the caller's own cancellation is
      // rechecked here and an aborted start stops before it gathers the rest.
      cancellationToken.ThrowIfCancellationRequested();
      var bases = _hosts.Where(host => host.Candidate.Address.AddressFamily == server.EndPoint.AddressFamily).ToArray();
      Task<GatheredRelayedCandidate?>[] relayedTasks = [.. bases.Select((host, index) => IceCandidateGatherer.GatherRelayedAsync(host, server, gathering.Token, (ushort)(IceCandidateGatherer.DefaultLocalPreference - index)))];
      GatheredRelayedCandidate?[] gathered;
      try
      {
        gathered = await Task.WhenAll(relayedTasks).ConfigureAwait(false);
      }
      catch
      {
        // WhenAll has waited for every task, so a sibling that already succeeded holds an
        // allocation that was never registered; release those before the failure propagates.
        foreach (var relayedTask in relayedTasks)
        {
          if (relayedTask.Status == TaskStatus.RanToCompletion && relayedTask.Result?.Transport is { } orphan)
          {
            await orphan.DisposeAsync().ConfigureAwait(false);
          }
        }

        throw;
      }

      foreach (var relayed in gathered)
      {
        if (relayed is null)
        {
          continue;
        }

        var candidate = relayed.Candidate;
        if (!AddLocalCandidate(candidate))
        {
          // RFC 8445 section 5.1.1.2 discards a relayed candidate identical to one already
          // gathered, and its allocation goes with it.
          await relayed.Transport.DisposeAsync().ConfigureAwait(false);
          continue;
        }

        relayed.Transport.RequestVerificationPassword = LocalPassword;
        relayed.Transport.RequestReceived += (message, remote) => OnBindingRequest(message, remote, relayed.Transport, candidate);
        lock (_gate)
        {
          _allocations.Add(relayed.Transport);
          _allocationsByRelayed[candidate.EndPoint] = relayed.Transport;
        }

        Raise(LocalCandidateDiscovered, candidate);
      }
    }

    // An aborted start must not reach the running pacing loop.
    cancellationToken.ThrowIfCancellationRequested();
    lock (_gate)
    {
      RebuildChecklist();
      _pacingLoop = Task.Run(() => RunPacingLoopAsync(_closed.Token), _closed.Token);
    }

    Raise(LocalGatheringCompleted);
  }

  private static StunMessage BuildErrorResponse(StunMessage request)
  {
    return new StunMessage(StunMessageType.BindingErrorResponse, request.TransactionId, [StunAttribute.ErrorCode(487, "Role Conflict")]);
  }

  private static StunMessage BuildSuccessResponse(StunMessage request, IPEndPoint remote)
  {
    // The mapped address is the source transport address of the request, section 7.3.1.2. The
    // response carries no USERNAME, section 7.2.2.
    return new StunMessage(StunMessageType.BindingSuccessResponse, request.TransactionId, [StunAttribute.XorMappedAddress(remote, request.TransactionId.Span)]);
  }

  private static StunMessage BuildUnknownAttributesErrorResponse(StunMessage request, IReadOnlyList<ushort> unknownTypes)
  {
    var value = new byte[unknownTypes.Count * 2];
    for (var index = 0; index < unknownTypes.Count; index++)
    {
      BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(index * 2), unknownTypes[index]);
    }

    return new StunMessage(
        StunMessageType.BindingErrorResponse,
        request.TransactionId,
        [StunAttribute.ErrorCode(420, "Unknown Attribute"), StunAttribute.Create(StunAttributeType.UnknownAttributes, value)]);
  }

  private static string GenerateCredential(int length)
  {
    var chars = new char[length];
    for (var i = 0; i < length; i++)
    {
      chars[i] = CredentialAlphabet[RandomNumberGenerator.GetInt32(CredentialAlphabet.Length)];
    }

    return new string(chars);
  }

  private static ulong NextTieBreaker()
  {
    return BinaryPrimitives.ReadUInt64BigEndian(RandomNumberGenerator.GetBytes(8));
  }

  private static void Raise(Action? handler)
  {
    try
    {
      handler?.Invoke();
    }
    catch (Exception)
    {
    }
  }

  // A faulty subscriber must not fault the receive loop, the pacing loop or the caller of
  // StartAsync, so handler exceptions are dropped at the event boundary.
  private static void Raise<T>(Action<T>? handler, T argument)
  {
    try
    {
      handler?.Invoke(argument);
    }
    catch (Exception)
    {
    }
  }

  private static bool TryGetMappedAddress(StunMessage response, [NotNullWhen(true)] out IPEndPoint? mapped)
  {
    return response.TryGetEndpoint(StunAttributeType.XorMappedAddress, out mapped)
        || response.TryGetEndpoint(StunAttributeType.MappedAddress, out mapped);
  }

  // A candidate whose transport address is already gathered is not kept, which RFC 8445
  // section 5.1.1.2 requires of a relayed one. Callers raise the discovered event only for an
  // added candidate.
  private bool AddLocalCandidate(IceCandidate candidate)
  {
    lock (_gate)
    {
      if (_localCandidates.Any(existing => existing.EndPoint.Equals(candidate.EndPoint)))
      {
        return false;
      }

      _localCandidates.Add(candidate);
      return true;
    }
  }

  // RFC 8445 section 7.2.5.1: the loser of a role conflict switches roles, changes the
  // tiebreaker, and rechecks the pair that drew the 487.
  private void ApplyRoleConflictResponse(IceCandidatePair pair)
  {
    lock (_gate)
    {
      if (_disposed != 0)
      {
        // A late 487 must not switch roles or rebuild the checklist of a disposed agent.
        return;
      }

      SwitchRoleLocked();
      _tieBreaker = NextTieBreaker();
      _checklist.EnqueueTriggered(pair);
      RebuildChecklist();
    }
  }

  // RFC 8445 section 11 recommends a channel towards the remote candidate once ICE completes.
  // A bind that fails leaves the pair on Send and Data indications, which carry the same data.
  private async Task BindChannelAsync(TurnAllocation allocation, IPEndPoint remote)
  {
    try
    {
      await allocation.BindChannelAsync(remote, _closed.Token).ConfigureAwait(false);
    }
    catch (Exception exception) when (exception is TurnException or OperationCanceledException or ObjectDisposedException or SocketException)
    {
    }
  }

  // RFC 8445 section 8.1.1: the controlling agent repeats a valid pair's check with
  // USE-CANDIDATE. Returns false when no valid pair is left to nominate. Callers hold the gate.
  private bool NominateNextValidPairLocked()
  {
    var target = _checklist.ValidPairs
        .Where(candidate => !candidate.Nominated)
        .MaxBy(static candidate => candidate.Priority);
    if (target is null)
    {
      return false;
    }

    _nominatedOnce = true;
    _nominationTargets.Add(target);
    _checklist.EnqueueTriggered(target);
    return true;
  }

  // RFC 8445 sections 7.3.1.1 through 7.3.1.5 for an inbound check the transport already
  // authenticated, which reached the given local candidate.
  private void OnBindingRequest(StunMessage request, IPEndPoint remote, IIceTransport transport, IceCandidate local)
  {
    if (!request.IsRequest)
    {
      return;
    }

    if (!request.TryGetString(StunAttributeType.Username, out var username)
        || !username.StartsWith(LocalUsernameFragment + ":", StringComparison.Ordinal))
    {
      // Section 7.3: the part before the colon must be this agent's username fragment.
      return;
    }

    // RFC 8489 section 9.1.3 answers with the integrity attribute the request itself carried,
    // and the transport admits only authenticated requests to this handler.
    var answerAlgorithm = request.Contains(StunAttributeType.MessageIntegritySha256)
        ? StunIntegrityAlgorithm.Sha256
        : StunIntegrityAlgorithm.Sha1;

    // RFC 8489 section 6.3.1 answers unknown comprehension-required attributes with 420 before
    // the method-usage checking, so this gate precedes the required-attribute checks below.
    var unknownTypes = request.GetUnknownComprehensionRequiredAttributes();
    if (unknownTypes.Count > 0)
    {
      transport.SendSigned(BuildUnknownAttributesErrorResponse(request, unknownTypes), LocalPassword, answerAlgorithm, remote);
      return;
    }

    if (!request.TryGetUInt32(StunAttributeType.Priority, out var peerPriority))
    {
      // Section 7.1.1: the PRIORITY attribute is required in a connectivity check.
      return;
    }

    IceCandidate? learned = null;
    IceCandidatePair? selected = null;
    lock (_gate)
    {
      if (_disposed != 0)
      {
        // A queued request answered after DisposeAsync must not select a pair, raise
        // PairSelected, or start a keepalive on the token of the disposed source.
        return;
      }

      var roleAttribute = Role == IceRole.Controlling ? StunAttributeType.IceControlling : StunAttributeType.IceControlled;
      var conflicts = request.TryGetUInt64(roleAttribute, out var peerTieBreaker);
      if (conflicts)
      {
        // Section 7.3.1.1: the agent with the smaller tiebreaker answers 487 and retains its
        // role, so a controlling agent retains on >= and a controlled agent retains on <.
        var retainsRole = Role == IceRole.Controlling ? _tieBreaker >= peerTieBreaker : _tieBreaker < peerTieBreaker;
        if (retainsRole)
        {
          transport.SendSigned(BuildErrorResponse(request), LocalPassword, answerAlgorithm, remote);
          return;
        }

        SwitchRoleLocked();
        RebuildChecklist();
      }

      transport.SendSigned(BuildSuccessResponse(request, remote), LocalPassword, answerAlgorithm, remote);

      var remoteCandidate = _remoteCandidates.FirstOrDefault(candidate => candidate.EndPoint.Equals(remote) && candidate.ComponentId == local.ComponentId);
      if (remoteCandidate is null)
      {
        if (_remoteCandidates.Count >= _pairCountLimit)
        {
          // A peer spraying source addresses must not grow the tables past the pair budget.
          return;
        }

        // Section 7.3.1.3: the source address is a new peer-reflexive remote candidate whose
        // priority is the request's PRIORITY and whose foundation is arbitrary and distinct.
        remoteCandidate = new IceCandidate
        {
          Foundation = IceCandidate.ComputeFoundation(IceCandidateType.PeerReflexive, local.Address, remote.Address, remote.Port.ToString(CultureInfo.InvariantCulture)),
          Priority = peerPriority,
          Address = remote.Address,
          Port = remote.Port,
          Type = IceCandidateType.PeerReflexive,
          ComponentId = local.ComponentId,
        };
        _remoteCandidates.Add(remoteCandidate);
        learned = remoteCandidate;
      }

      // Section 7.3.1.4: look the constructed pair up in the checklist and trigger a check.
      var probe = new IceCandidatePair(local, remoteCandidate, Role);
      var found = _checklist.FindPair(probe) ?? _checklist.AddPair(probe);
      if (found is null)
      {
        return;
      }

      var useCandidate = request.Contains(StunAttributeType.UseCandidate);
      if (found.State == IceCandidatePairState.Succeeded)
      {
        if (useCandidate)
        {
          var valid = _checklist.ValidPairs.FirstOrDefault(candidate => candidate.Equals(found));
          if (valid is not null)
          {
            valid.Nominated = true;
            PruneCheckedComponentLocked(valid);
          }
        }
      }
      else if (_checklist.State != IceChecklistState.Completed)
      {
        if (found.State == IceCandidatePairState.InProgress && _pendingChecks.TryGetValue(found, out var supersededTransactionId))
        {
          // Section 7.3.1.4: the triggered check replaces the in-progress transaction, which
          // stops retransmitting and must not be scored as a failure.
          transport.CancelRequest(supersededTransactionId);
        }

        _checklist.EnqueueTriggered(found);
        if (useCandidate)
        {
          _nominationTargets.Add(found);
        }
      }

      selected = TryCompleteLocked();
    }

    if (learned is not null)
    {
      Raise(RemoteCandidateLearned, learned);
    }

    if (selected is not null)
    {
      Raise(PairSelected, selected);
      _ = RunKeepaliveAsync(selected, _closed.Token);
    }
  }

  private void OnCheckFailed(IceCandidatePair pair)
  {
    lock (_gate)
    {
      if (_disposed != 0)
      {
        // A check finishing after DisposeAsync must not fail the checklist or complete Completion.
        return;
      }

      OnCheckFailedCore(pair);
    }
  }

  private void OnCheckFailedCore(IceCandidatePair pair)
  {
    pair.State = IceCandidatePairState.Failed;
    if (_nominationTargets.Remove(pair))
    {
      _checklist.RemoveValidPair(pair);
      // Section 7.3.1.5 fails a controlled agent here; a controlling agent nominates its next valid pair instead (section 8.1.1) and fails only when none is left.
      if (Role != IceRole.Controlling || _nominatedSucceeded || !NominateNextValidPairLocked())
      {
        _checklist.Fail();
      }
    }

    TryCompleteLocked();
  }

  // RFC 8445 sections 7.2.5.3.1 through 7.2.5.3.4 and 8.1.1 for a successful check response.
  private void OnCheckSucceeded(IceCandidatePair pair, StunMessage response)
  {
    IceCandidate? learned = null;
    IceCandidatePair? selected = null;
    lock (_gate)
    {
      if (_disposed != 0)
      {
        // A check completing after DisposeAsync must not raise PairSelected or start a
        // keepalive on the token of the disposed source.
        return;
      }

      if (!TryGetMappedAddress(response, out var mapped))
      {
        OnCheckFailedCore(pair);
        return;
      }

      var mappedEndPoint = mapped;
      if (mappedEndPoint.Address.AddressFamily != pair.Remote.Address.AddressFamily)
      {
        // Section 6.1.2.2 forms pairs only within one address family, so a mapped address of
        // the other family yields no valid pair and the check takes the failure path.
        OnCheckFailedCore(pair);
        return;
      }

      var localMatch = _localCandidates.FirstOrDefault(candidate => candidate.EndPoint.Equals(mappedEndPoint));
      if (localMatch is null)
      {
        if (_localCandidates.Count >= _pairCountLimit)
        {
          // A peer answering with fresh mapped addresses must not grow the tables past the
          // pair budget.
          OnCheckFailedCore(pair);
          return;
        }

        // Section 7.2.5.3.1: the mapped address is a new peer-reflexive local candidate whose
        // base is the local candidate that sent the request and whose priority is the PRIORITY
        // the request carried.
        localMatch = new IceCandidate
        {
          Foundation = IceCandidate.ComputeFoundation(IceCandidateType.PeerReflexive, pair.BaseEndPoint.Address, null, mappedEndPoint.ToString()),
          Priority = pair.Local.ComputeCheckPriority(),
          Address = mappedEndPoint.Address,
          Port = mappedEndPoint.Port,
          Type = IceCandidateType.PeerReflexive,
          ComponentId = pair.Local.ComponentId,
          RelatedAddress = pair.BaseEndPoint.Address,
          RelatedPort = pair.BaseEndPoint.Port,
        };
        _localCandidates.Add(localMatch);
        learned = localMatch;
      }

      // Section 7.2.5.3.2: the valid pair is the mapped local candidate against the destination
      // remote candidate, reusing the checklist's pair when it is equal.
      var valid = _checklist.AddValidPair(_checklist.FindPair(new IceCandidatePair(localMatch, pair.Remote, Role)) ?? new IceCandidatePair(localMatch, pair.Remote, Role));
      pair.State = IceCandidatePairState.Succeeded;
      valid.State = IceCandidatePairState.Succeeded;
      _checklist.UnfreezeFoundation(pair.Foundation);

      if (_nominationTargets.Remove(pair) || _nominationTargets.Remove(valid))
      {
        valid.Nominated = true;
        // Section 8.1.1: a nomination that succeeded is final for the session, so the
        // selection stays closed across any later role switch.
        _nominatedSucceeded = true;
        PruneCheckedComponentLocked(valid);
      }

      // Section 8.1.1: the controlling agent picks one valid pair for nomination and repeats its
      // check with USE-CANDIDATE. The stopping criterion here is the first succeeded pair.
      if (Role == IceRole.Controlling && !_nominatedOnce && !_nominatedSucceeded)
      {
        NominateNextValidPairLocked();
      }

      selected = TryCompleteLocked();
    }

    if (learned is not null)
    {
      Raise(LocalCandidateDiscovered, learned);
    }

    if (selected is not null)
    {
      Raise(PairSelected, selected);
      _ = RunKeepaliveAsync(selected, _closed.Token);
    }
  }

  // The pacing loop runs each check detached, so an exception the transports did not turn into a
  // failed response is caught here instead of stranding the pair InProgress.
  private async Task PerformCheckAsync(IceCandidatePair pair, CancellationToken cancellationToken)
  {
    try
    {
      await SendCheckAsync(pair, cancellationToken).ConfigureAwait(false);
    }
    catch (Exception exception) when (exception is not OperationCanceledException)
    {
      lock (_gate)
      {
        _pendingChecks.Remove(pair);
      }

      OnCheckFailed(pair);
    }
  }

  // A permission the relay refuses leaves the pairs behind it to fail on their own checks.
  private async Task PermitAsync(TurnAllocation allocation, IPAddress address)
  {
    try
    {
      await allocation.EnsurePermissionAsync(new IPEndPoint(address, 0)).ConfigureAwait(false);
    }
    catch (Exception exception) when (exception is TurnException or OperationCanceledException or ObjectDisposedException or SocketException)
    {
    }
  }

  // RFC 8445 section 8.1.2: nomination ends the checks for its component. The pruned pairs'
  // in-progress transactions are cancelled, which retransmits no further and is not scored as a
  // failure. Callers hold the gate.
  private void PruneCheckedComponentLocked(IceCandidatePair nominated)
  {
    foreach (var removed in _checklist.PruneComponent(nominated.Local.ComponentId, nominated))
    {
      if (removed.State == IceCandidatePairState.InProgress
          && _pendingChecks.TryGetValue(removed, out var transactionId)
          && TryResolveTransport(removed.Local, out var transport)
          && transport is not null)
      {
        transport.CancelRequest(transactionId);
        _pendingChecks.Remove(removed);
      }
    }
  }

  // Re-runs the RFC 8445 section 6.1.2 steps for updated candidates or a new role, carrying the
  // states, valid list, triggered-check order, and nomination targets of the previous checklist
  // forward by pair identity. Callers hold the gate.
  private void RebuildChecklist()
  {
    var previous = _checklist;
    var fresh = new IceChecklist(_pairCountLimit);
    foreach (var formed in IceChecklist.FormPairs([.. _localCandidates], [.. _remoteCandidates], Role, _pairCountLimit))
    {
      if (fresh.AddPair(formed) is not { } stored)
      {
        continue;
      }

      var earlier = previous.FindPair(stored);
      if (earlier is not null)
      {
        stored.State = earlier.State == IceCandidatePairState.InProgress ? IceCandidatePairState.Waiting : earlier.State;
        stored.Nominated = earlier.Nominated;
      }
    }

    if (previous.State == IceChecklistState.Running && _selectedPair is null)
    {
      // RFC 8445 section 6.1.2.6 and RFC 8838 section 12 place every pair this rebuild formed.
      fresh.SetInitialPairStates(previous);
    }

    foreach (var valid in previous.ValidPairs)
    {
      var entry = fresh.AddValidPair(fresh.FindPair(valid) ?? valid);
      entry.Nominated = valid.Nominated;
    }

    fresh.RequeueTriggeredFrom(previous);

    var targets = _nominationTargets.Select(target => fresh.FindPair(target) ?? target).ToArray();
    _nominationTargets.Clear();
    foreach (var target in targets)
    {
      _nominationTargets.Add(target);
    }

    var pending = _pendingChecks.ToArray();
    _pendingChecks.Clear();
    foreach (var entry in pending)
    {
      _pendingChecks[fresh.FindPair(entry.Key) ?? entry.Key] = entry.Value;
    }

    _checklist = fresh;
  }

  // RFC 8445 section 11: an unauthenticated Binding indication on the selected pair every Tr.
  // The deviation is that keepalives run on the interval unconditionally; there is no data
  // path yet that would suppress them.
  private async Task RunKeepaliveAsync(IceCandidatePair pair, CancellationToken cancellationToken)
  {
    try
    {
      var remote = pair.Remote.EndPoint;
      while (true)
      {
        await _delayAsync(KeepaliveInterval, cancellationToken).ConfigureAwait(false);

        // This task is detached, so unlike the other callers it must take the gate itself:
        // StartAsync writes the transport registries while gathering is still running.
        IIceTransport? transport;
        lock (_gate)
        {
          transport = TryResolveTransport(pair.Local, out var resolved) ? resolved : null;
        }

        if (transport is null)
        {
          return;
        }

        var indication = new StunMessage(StunMessageType.BindingIndication, StunMessage.GenerateTransactionId(), []);
        transport.Send(indication.WriteWithFingerprint(), remote);
      }
    }
    catch (OperationCanceledException)
    {
    }
    catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
    {
    }
  }

  // The Ta pacing of RFC 8445 section 6.1.4.2 for the single checklist.
  private async Task RunPacingLoopAsync(CancellationToken cancellationToken)
  {
    try
    {
      while (true)
      {
        cancellationToken.ThrowIfCancellationRequested();
        IceCandidatePair? pair;
        lock (_gate)
        {
          pair = _checklist.TakeNextCheck();
          if (pair is null)
          {
            if (_checklist.State != IceChecklistState.Running)
            {
              return;
            }

            if (_remoteCredentialsSupplied && _remoteCandidates.Count > 0 && _checklist.Pairs.Count == 0)
            {
              // Signaled remote candidates formed no pair, so no check will ever run. A
              // non-empty checklist reaching no pending work is instead the all-terminal state
              // of section 7.2.5.4, which stays Running while a nomination is awaited.
              _checklist.Fail();
              TryCompleteLocked();
              return;
            }
          }
        }

        if (pair is not null)
        {
          _ = PerformCheckAsync(pair, cancellationToken);
        }

        await _delayAsync(PacingInterval, cancellationToken).ConfigureAwait(false);
      }
    }
    catch (OperationCanceledException)
    {
    }
  }

  // RFC 8445 section 7.2.4: send the check from the local candidate's base, and section 7.2.5.2
  // for the outcomes. Responses from an unexpected source never complete the transaction, so
  // the pair fails through the transaction timeout.
  private async Task SendCheckAsync(IceCandidatePair pair, CancellationToken cancellationToken)
  {
    StunMessage request;
    IIceTransport transport;
    string remotePassword;
    lock (_gate)
    {
      if (_remotePassword is null || _remoteUsernameFragment is null)
      {
        // The peer's credentials have not arrived yet; retry at the next Ta.
        pair.State = IceCandidatePairState.Waiting;
        return;
      }

      if (!TryResolveTransport(pair.Local, out var resolved) || resolved is null)
      {
        OnCheckFailedCore(pair);
        return;
      }

      transport = resolved;

      remotePassword = _remotePassword;
      request = IceConnectivityCheck.BuildRequest(
          pair,
          _tieBreaker,
          Role == IceRole.Controlling && _nominationTargets.Contains(pair),
          LocalUsernameFragment,
          _remoteUsernameFragment);
      _pendingChecks[pair] = request.TransactionId.ToArray();
    }

    StunMessage? response;
    try
    {
      response = await transport.SendRequestAsync(request, remotePassword, pair.Remote.EndPoint, cancellationToken).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      lock (_gate)
      {
        // Drop only this transaction's id; a triggered recheck may already own the pair again.
        if (_pendingChecks.TryGetValue(pair, out var recorded) && recorded.AsSpan().SequenceEqual(request.TransactionId.Span))
        {
          _pendingChecks.Remove(pair);
        }
      }

      return;
    }
    catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
    {
      response = null;
    }

    lock (_gate)
    {
      if (!_pendingChecks.TryGetValue(pair, out var expectedTransactionId))
      {
        return;
      }

      if (!expectedTransactionId.AsSpan().SequenceEqual((response ?? request).TransactionId.Span))
      {
        // A triggered recheck replaced this transaction. A response to the superseded one is
        // stale: it scores nothing and must not retire the check that now owns the pair.
        return;
      }

      _pendingChecks.Remove(pair);
    }

    if (response is null || response.IsIndication)
    {
      // Section 7.2.5.2.3 timeout and 7.2.5.2.4 for an unusable answer.
      OnCheckFailed(pair);
    }
    else if (response.IsSuccessResponse)
    {
      OnCheckSucceeded(pair, response);
    }
    else if (response.TryGetErrorCode(out var errorCode) && errorCode.Code == 487)
    {
      ApplyRoleConflictResponse(pair);
    }
    else
    {
      OnCheckFailed(pair);
    }
  }

  // A role switch ends the current nomination round. Section 8.1.1 makes nomination a
  // controlling-role procedure, so an agent regaining that role must be able to run it again,
  // and an agent losing the role must not complete through its own checks, so the pending
  // nomination targets die with the round.
  private void SwitchRoleLocked()
  {
    Role = Role == IceRole.Controlling ? IceRole.Controlled : IceRole.Controlling;
    _nominatedOnce = false;
    _nominationTargets.Clear();
  }

  // RFC 8445 section 7.2.5.4 with section 6.1.2.1: conclude once every component has a
  // nominated valid pair, or fail once the checks are exhausted without one. Callers hold the
  // gate.
  private IceCandidatePair? TryCompleteLocked()
  {
    _checklist.UpdateState();
    if (_checklist.State == IceChecklistState.Completed)
    {
      if (_selectedPair is not null)
      {
        return null;
      }

      _selectedPair = _checklist.ValidPairs.First(static candidate => candidate.Nominated);
      _completion.TrySetResult(_selectedPair);
      return _selectedPair;
    }

    if (_checklist.State == IceChecklistState.Failed)
    {
      _completion.TrySetException(new IceConnectivityFailedException());
    }

    return null;
  }

  // RFC 8445 section 3 makes a relayed candidate its own base, so it speaks through its
  // allocation and every other candidate through the host socket behind its base. Callers hold
  // the gate.
  private bool TryResolveTransport(IceCandidate local, [NotNullWhen(true)] out IIceTransport? transport)
  {
    if (local.Type == IceCandidateType.Relay)
    {
      transport = _allocationsByRelayed.GetValueOrDefault(local.EndPoint);
      return transport is not null;
    }

    var baseEndPoint = local.Type == IceCandidateType.Host ? local.EndPoint : local.RelatedEndPoint;
    transport = baseEndPoint is not null ? _hostsByBase.GetValueOrDefault(baseEndPoint)?.Transport : null;
    return transport is not null;
  }
}
