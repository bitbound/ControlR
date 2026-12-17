using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using ControlR.WebRtc.Dtls;
using ControlR.WebRtc.Stun;

namespace ControlR.WebRtc.Ice;

// Drives connectivity checks with one peer per RFC 8445: gathers candidates, answers inbound
// checks as a STUN server, schedules ordinary and triggered checks on Ta, learns
// peer-reflexive candidates, nominates one pair as the controlling agent, keeps NAT bindings
// alive with Binding indications, and concludes the session. M2 covers host and
// server-reflexive candidates over UDP in a single one-component checklist.
public sealed class IceAgent : IAsyncDisposable
{
  // RFC 8839 section 5.1 ICE-CHAR subset for the generated short-term credentials.
  private const string CredentialAlphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+/";
  private const int LocalPasswordLength = 24;
  private const int LocalUsernameFragmentLength = 8;

  // RFC 8445 section 11 Tr of 15 seconds and section 14.2 default Ta of 50 ms.
  private static readonly TimeSpan _defaultKeepaliveInterval = TimeSpan.FromSeconds(15);
  private static readonly TimeSpan _defaultPacingInterval = TimeSpan.FromMilliseconds(50);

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

  private IceChecklist _checklist;
  private int _disposed;
  private bool _nominatedOnce;
  private bool _nominatedSucceeded;
  private Task? _pacingLoop;
  private bool _remoteCredentialsSupplied;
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
      int pairCountLimit = IceChecklist.DefaultPairCountLimit)
  {
    Role = role;
    _stunServer = stunServer;
    _includeLoopbackCandidates = includeLoopbackCandidates;
    PacingInterval = pacingInterval ?? _defaultPacingInterval;
    KeepaliveInterval = keepaliveInterval ?? _defaultKeepaliveInterval;
    // RFC 8445 section 11 forbids a Tr below 15 seconds and section 14.2 forbids checks sent
    // more often than once every 5 ms.
    ArgumentOutOfRangeException.ThrowIfLessThan(PacingInterval, TimeSpan.FromMilliseconds(5));
    ArgumentOutOfRangeException.ThrowIfLessThan(KeepaliveInterval, TimeSpan.FromSeconds(15));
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

  // Supplies the peer's session credentials and candidate list. Rebuilds the checklist so the
  // RFC 8445 section 6.1.2 steps run again over the updated candidates.
  public void AddRemoteCandidates(IEnumerable<IceCandidate> candidates, string remoteUsernameFragment, string remotePassword)
  {
    ArgumentNullException.ThrowIfNull(candidates);
    ArgumentNullException.ThrowIfNull(remoteUsernameFragment);
    ArgumentNullException.ThrowIfNull(remotePassword);
    lock (_gate)
    {
      _remoteUsernameFragment = remoteUsernameFragment;
      _remotePassword = remotePassword;
      _remoteCredentialsSupplied = true;
      foreach (var candidate in candidates)
      {
        // A peer-reflexive candidate learned from an inbound request is superseded by the
        // signaled candidate for the same transport address. RFC 8445 section 7.3.1.3.
        _remoteCandidates.RemoveAll(learned => learned.Type == IceCandidateType.PeerReflexive
            && learned.EndPoint.Equals(candidate.EndPoint) && learned.ComponentId == candidate.ComponentId);
        if (!_remoteCandidates.Any(existing => existing.EndPoint.Equals(candidate.EndPoint) && existing.ComponentId == candidate.ComponentId))
        {
          _remoteCandidates.Add(candidate);
        }
      }

      // Section 7.2.5.3.4: once a component is nominated its ICE processing is concluded, so a
      // late trickled candidate must not reopen the checklist and re-trigger checks.
      if (_selectedPair is null)
      {
        RebuildChecklist();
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
    foreach (var host in _hosts)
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

  // Returns the selected pair's socket as a datagram channel to the peer, or null until a pair
  // is selected.
  public IDtlsDatagramTransport? OpenSelectedPair()
  {
    lock (_gate)
    {
      if (_selectedPair is null
          || !_hostsByBase.TryGetValue(_selectedPair.BaseEndPoint, out var host)
          || host is null)
      {
        return null;
      }

      return new IcePairDatagramTransport(host.Transport, _selectedPair.Remote.EndPoint);
    }
  }

  // Gathers host candidates and, with a STUN server configured, the server-reflexive ones,
  // wires each socket to answer inbound checks, then starts the Ta-paced check loop.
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
      host.Transport.RequestReceived += (message, remote) => OnBindingRequest(message, remote, captured);
      _hosts.Add(host);
      _hostsByBase[host.Candidate.EndPoint] = host;
      lock (_gate)
      {
        _localCandidates.Add(host.Candidate);
      }

      Raise(LocalCandidateDiscovered, host.Candidate);
    }

    if (_stunServer is not null)
    {
      var gathered = await Task.WhenAll(_hosts.Select((host, index) => IceCandidateGatherer.GatherServerReflexiveAsync(host, _stunServer, cancellationToken, (ushort)(IceCandidateGatherer.DefaultLocalPreference - index)))).ConfigureAwait(false);
      foreach (var candidate in gathered)
      {
        if (candidate is null)
        {
          continue;
        }

        lock (_gate)
        {
          if (!_localCandidates.Any(existing => existing.EndPoint.Equals(candidate.EndPoint)))
          {
            _localCandidates.Add(candidate);
          }
        }

        Raise(LocalCandidateDiscovered, candidate);
      }
    }

    lock (_gate)
    {
      RebuildChecklist();
      _pacingLoop = Task.Run(() => RunPacingLoopAsync(_closed.Token), _closed.Token);
    }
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

  // RFC 8445 section 7.2.5.1: the loser of a role conflict switches roles, changes the
  // tiebreaker, and rechecks the pair that drew the 487.
  private void ApplyRoleConflictResponse(IceCandidatePair pair)
  {
    lock (_gate)
    {
      SwitchRoleLocked();
      _tieBreaker = NextTieBreaker();
      _checklist.EnqueueTriggered(pair);
      RebuildChecklist();
    }
  }

  // RFC 8445 sections 7.3.1.1 through 7.3.1.5 for an inbound connectivity check. The pump has
  // already authenticated the request against the local password.
  private void OnBindingRequest(StunMessage request, IPEndPoint remote, GatheredHostCandidate host)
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
      host.Transport.SendSigned(BuildUnknownAttributesErrorResponse(request, unknownTypes), LocalPassword, answerAlgorithm, remote);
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
      var roleAttribute = Role == IceRole.Controlling ? StunAttributeType.IceControlling : StunAttributeType.IceControlled;
      var conflicts = request.TryGetUInt64(roleAttribute, out var peerTieBreaker);
      if (conflicts)
      {
        // Section 7.3.1.1: the agent with the smaller tiebreaker answers 487 and retains its
        // role, so a controlling agent retains on >= and a controlled agent retains on <.
        var retainsRole = Role == IceRole.Controlling ? _tieBreaker >= peerTieBreaker : _tieBreaker < peerTieBreaker;
        if (retainsRole)
        {
          host.Transport.SendSigned(BuildErrorResponse(request), LocalPassword, answerAlgorithm, remote);
          return;
        }

        SwitchRoleLocked();
        RebuildChecklist();
      }

      host.Transport.SendSigned(BuildSuccessResponse(request, remote), LocalPassword, answerAlgorithm, remote);

      var remoteCandidate = _remoteCandidates.FirstOrDefault(candidate => candidate.EndPoint.Equals(remote) && candidate.ComponentId == host.Candidate.ComponentId);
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
          Foundation = IceCandidate.ComputeFoundation(IceCandidateType.PeerReflexive, host.Candidate.Address, remote.Address, remote.Port.ToString(CultureInfo.InvariantCulture)),
          Priority = peerPriority,
          Address = remote.Address,
          Port = remote.Port,
          Type = IceCandidateType.PeerReflexive,
          ComponentId = host.Candidate.ComponentId,
        };
        _remoteCandidates.Add(remoteCandidate);
        learned = remoteCandidate;
      }

      // Section 7.3.1.4: look the constructed pair up in the checklist and trigger a check.
      var probe = new IceCandidatePair(host.Candidate, remoteCandidate, Role);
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
          host.Transport.CancelRequest(supersededTransactionId);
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
      OnCheckFailedCore(pair);
    }
  }

  private void OnCheckFailedCore(IceCandidatePair pair)
  {
    pair.State = IceCandidatePairState.Failed;
    if (_nominationTargets.Remove(pair))
    {
      _checklist.RemoveValidPair(pair);
      _checklist.Fail();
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
        var target = _checklist.ValidPairs
            .Where(candidate => !candidate.Nominated)
            .MaxBy(static candidate => candidate.Priority);
        if (target is not null)
        {
          _nominatedOnce = true;
          _nominationTargets.Add(target);
          _checklist.EnqueueTriggered(target);
        }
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

  // RFC 8445 section 7.2.4: send the check from the local candidate's base, and section 7.2.5.2
  // for the outcomes. Responses from an unexpected source never complete the transaction, so
  // the pair fails through the transaction timeout.
  private async Task PerformCheckAsync(IceCandidatePair pair, CancellationToken cancellationToken)
  {
    StunMessage request;
    GatheredHostCandidate host;
    string remotePassword;
    lock (_gate)
    {
      if (_remotePassword is null || _remoteUsernameFragment is null)
      {
        // The peer's credentials have not arrived yet; retry at the next Ta.
        pair.State = IceCandidatePairState.Waiting;
        return;
      }

      if (!_hostsByBase.TryGetValue(pair.BaseEndPoint, out GatheredHostCandidate? hostCandidate) || hostCandidate is null)
      {
        pair.State = IceCandidatePairState.Failed;
        TryCompleteLocked();
        return;
      }

      host = hostCandidate;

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
      response = await host.Transport.SendRequestAsync(request, remotePassword, pair.Remote.EndPoint, cancellationToken).ConfigureAwait(false);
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

      if (expectedTransactionId.AsSpan().SequenceEqual((response ?? request).TransactionId.Span))
      {
        _pendingChecks.Remove(pair);
      }
      else if (response is null)
      {
        // RFC 8445 section 7.3.1.4: a triggered check cancels an In-Progress transaction, and the silence of a cancelled one is not a failure.
        return;
      }
      else
      {
        // RFC 8445 section 7.3.1.4: a cancelled transaction still waits for its response, so this
        // one counts, and it retires the triggered recheck that replaced it.
        _pendingChecks.Remove(pair);
        host.Transport.CancelRequest(expectedTransactionId);
      }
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

  // RFC 8445 section 8.1.2: nomination ends the checks for its component. The pruned pairs'
  // in-progress transactions are cancelled, which retransmits no further and is not scored as a
  // failure. Callers hold the gate.
  private void PruneCheckedComponentLocked(IceCandidatePair nominated)
  {
    foreach (var removed in _checklist.PruneComponent(nominated.Local.ComponentId, nominated))
    {
      if (removed.State == IceCandidatePairState.InProgress
          && _pendingChecks.TryGetValue(removed, out var transactionId)
          && _hostsByBase.TryGetValue(removed.BaseEndPoint, out var host))
      {
        host.Transport.CancelRequest(transactionId);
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
      while (true)
      {
        await _delayAsync(KeepaliveInterval, cancellationToken).ConfigureAwait(false);
        if (!_hostsByBase.TryGetValue(pair.BaseEndPoint, out var host))
        {
          return;
        }

        var indication = new StunMessage(StunMessageType.BindingIndication, StunMessage.GenerateTransactionId(), []);
        host.Transport.Send(indication.WriteWithFingerprint(), pair.Remote.EndPoint);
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
}
