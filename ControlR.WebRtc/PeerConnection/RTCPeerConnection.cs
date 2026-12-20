using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using ControlR.WebRtc.DataChannels;
using ControlR.WebRtc.Dtls;
using ControlR.WebRtc.Ice;
using ControlR.WebRtc.Sdp;
using ControlR.WebRtc.Signaling;
using ControlR.WebRtc.Turn;

namespace ControlR.WebRtc.PeerConnection;

/// <summary>
/// The JSEP surface for a session that carries only a data m-section: create a description,
/// exchange it over any reliable ordered channel, feed candidates in as they trickle, and open
/// data channels once the connection is <see cref="RTCPeerConnectionState.Connected"/>. Unlike
/// the browser, <see cref="CreateDataChannelAsync"/> requires the connection first rather than
/// queueing channels. Forward a raised <see cref="IceGatheringCompleted"/> to the peer as the
/// null candidate to <see cref="AddIceCandidateAsync"/>. `turns:`, `stuns:`, and `transport=tcp`
/// servers are skipped: the TURN client dials UDP only.
/// </summary>
public sealed class RTCPeerConnection : IAsyncDisposable
{
  private const string DataMid = "data";
  private const ushort SctpPort = 5000;
  private const string StunScheme = "stun:";

  private readonly RTCConfiguration _configuration;
  private readonly ConcurrentQueue<Action> _eventQueue = new();
  private readonly SemaphoreSlim _gate = new(1, 1);
  private readonly List<RTCIceCandidate> _pendingRemoteCandidates = [];

  private IceAgent? _agent;
  private bool _agentStarted;
  private bool _closed;
  private bool _connectStarted;
  private Task? _connectTask;
  private int _drainScheduled;
  private RTCDtlsTransport? _dtls;
  private bool _isOfferer;
  private CancellationTokenSource _lifetimeCts = new();
  private RTCCertificate? _localCertificate;
  private DataSessionSdp? _localDescription;
  private bool _pendingEndOfCandidates;
  private DataSessionSdp? _remoteDescription;
  private RTCSctpTransport? _sctp;
  private int _state = (int)RTCPeerConnectionState.New;

  public RTCPeerConnection(RTCConfiguration? configuration = null)
  {
    _configuration = configuration ?? new RTCConfiguration();
  }

  public event Action<RTCPeerConnectionState>? ConnectionStateChange;
  public event Action<RTCDataChannel>? DataChannelReceived;
  public event Action<RTCIceCandidate>? IceCandidateGenerated;
  public event Action? IceGatheringCompleted;

  public RTCPeerConnectionState ConnectionState => (RTCPeerConnectionState)Volatile.Read(ref _state);

  internal bool RemoteEndOfCandidatesConveyed => _agent?.RemoteGatheringCompleted ?? false;

  /// <summary>
  /// Applies one remote candidate, or the end-of-candidates signal when <paramref name="candidate"/>
  /// is null. Candidates and the end signal that arrive before the agent can act on them are
  /// buffered and applied in order once it can. A malformed candidate throws on arrival, whether
  /// or not the agent exists yet, so the caller learns of its own bad input rather than having it
  /// surface later inside negotiation.
  /// </summary>
  public async Task AddIceCandidateAsync(RTCIceCandidate? candidate, CancellationToken cancellationToken = default)
  {
    ObjectDisposedException.ThrowIf(_closed, this);
    if (candidate is not null && !IceCandidateParser.TryParse(candidate.Candidate, out _, out var error))
    {
      throw new ArgumentException(error, nameof(candidate));
    }

    await _gate.WaitAsync(cancellationToken);
    try
    {
      ObjectDisposedException.ThrowIf(_closed, this);
      if (candidate is null)
      {
        if (CanApplyRemoteLocked())
        {
          _agent!.EndRemoteCandidates();
        }
        else
        {
          _pendingEndOfCandidates = true;
        }

        return;
      }

      if (!CanApplyRemoteLocked())
      {
        _pendingRemoteCandidates.Add(candidate);
        return;
      }

      ApplyRemoteCandidateLocked(candidate);
    }
    finally
    {
      _gate.Release();
    }
  }

  public async ValueTask CloseAsync()
  {
    await _gate.WaitAsync(CancellationToken.None);
    try
    {
      if (_closed)
      {
        return;
      }

      _closed = true;
    }
    finally
    {
      _gate.Release();
    }

    _lifetimeCts.Cancel();
    SetState(RTCPeerConnectionState.Closed);

    if (_connectTask is { } connectTask)
    {
      try
      {
        await connectTask;
      }
      catch (Exception)
      {
        // The peer is gone and the state is already Closed; the connect task's outcome no longer
        // matters.
      }
    }

    if (_sctp is { } sctp)
    {
      await sctp.DisposeAsync();
    }

    if (_dtls is { } dtls)
    {
      await dtls.DisposeAsync();
    }

    if (_agent is { } agent)
    {
      await agent.DisposeAsync();
    }

    _localCertificate?.Dispose();
  }

  /// <summary>
  /// Builds the answer to a received offer. The remote offer must be applied first with
  /// <see cref="SetRemoteDescriptionAsync"/>.
  /// </summary>
  public async Task<RTCSessionDescription> CreateAnswerAsync(CancellationToken cancellationToken = default)
  {
    ObjectDisposedException.ThrowIf(_closed, this);
    var (stunServer, turnServers) = await ResolveIceEndpointsAsync(cancellationToken);

    await _gate.WaitAsync(cancellationToken);
    try
    {
      ObjectDisposedException.ThrowIf(_closed, this);
      if (_remoteDescription is null || _isOfferer || _localDescription is not null || ConnectionState != RTCPeerConnectionState.New)
      {
        throw new InvalidOperationException("An answer is created only after the offerer's description is set on a fresh connection.");
      }

      var remote = _remoteDescription;
      var certificate = RTCCertificate.GenerateCertificate();
      try
      {
        var agent = CreateAgent(IceRole.Controlled, stunServer, turnServers);
        var description = new DataSessionSdp
        {
          Fingerprint = certificate.Fingerprint,
          IceOptions = remote.IceOptions?.Contains("trickle", StringComparer.Ordinal) == true ? ["trickle"] : null,
          IcePwd = agent.LocalPassword,
          IceUfrag = agent.LocalUsernameFragment,
          MaxMessageSize = remote.MaxMessageSize == 0
              ? DataSessionSdp.DefaultMaxMessageSize
              : Math.Min(remote.MaxMessageSize, DataSessionSdp.DefaultMaxMessageSize),
          Mid = remote.Mid,
          Setup = SdpSetupRole.Passive,
          SctpPort = SctpPort,
          TlsId = remote.TlsId is null ? null : DataSessionSdp.GenerateTlsId(),
        };
        var sdp = SdpSerializer.Serialize(description);

        _localCertificate = certificate;
        _agent = agent;
        _localDescription = description;
        return new RTCSessionDescription(RTCSdpType.Answer, sdp);
      }
      catch
      {
        certificate.Dispose();
        throw;
      }
    }
    finally
    {
      _gate.Release();
    }
  }

  /// <summary>
  /// Opens a channel once the connection is <see cref="RTCPeerConnectionState.Connected"/>.
  /// The browser queues channels created earlier; this stack does not, so wait for the state
  /// event first.
  /// </summary>
  public async ValueTask<RTCDataChannel> CreateDataChannelAsync(string label, string? protocol = null, CancellationToken cancellationToken = default)
  {
    await _gate.WaitAsync(cancellationToken);
    try
    {
      ObjectDisposedException.ThrowIf(_closed, this);
      if (ConnectionState != RTCPeerConnectionState.Connected)
      {
        throw new InvalidOperationException($"A data channel needs a Connected connection, but the state is {ConnectionState}.");
      }

      var sctp = _sctp ?? throw new InvalidOperationException("The connection is Connected without a transport.");
      return sctp.CreateDataChannel(label, protocol);
    }
    finally
    {
      _gate.Release();
    }
  }

  /// <summary>
  /// Creates the offer for this side. One offer per connection, and only while the peer has
  /// offered nothing: glare and renegotiation are outside this stack.
  /// </summary>
  public async Task<RTCSessionDescription> CreateOfferAsync(CancellationToken cancellationToken = default)
  {
    ObjectDisposedException.ThrowIf(_closed, this);
    if (_localDescription is not null || _remoteDescription is not null || ConnectionState != RTCPeerConnectionState.New)
    {
      throw new InvalidOperationException("An offer is created once on a fresh connection.");
    }

    var (stunServer, turnServers) = await ResolveIceEndpointsAsync(cancellationToken);

    await _gate.WaitAsync(cancellationToken);
    try
    {
      ObjectDisposedException.ThrowIf(_closed, this);
      if (_localDescription is not null || _remoteDescription is not null || ConnectionState != RTCPeerConnectionState.New)
      {
        throw new InvalidOperationException("An offer is created once on a fresh connection.");
      }

      var certificate = RTCCertificate.GenerateCertificate();
      try
      {
        var agent = CreateAgent(IceRole.Controlling, stunServer, turnServers);
        var description = new DataSessionSdp
        {
          Fingerprint = certificate.Fingerprint,
          IceOptions = ["trickle"],
          IcePwd = agent.LocalPassword,
          IceUfrag = agent.LocalUsernameFragment,
          Mid = DataMid,
          Setup = SdpSetupRole.Active,
          SctpPort = SctpPort,
          TlsId = DataSessionSdp.GenerateTlsId(),
        };
        var sdp = SdpSerializer.Serialize(description);

        _localCertificate = certificate;
        _agent = agent;
        _isOfferer = true;
        _localDescription = description;
        return new RTCSessionDescription(RTCSdpType.Offer, sdp);
      }
      catch
      {
        certificate.Dispose();
        throw;
      }
    }
    finally
    {
      _gate.Release();
    }
  }

  public async ValueTask DisposeAsync()
  {
    await CloseAsync();
    _gate.Dispose();
    _lifetimeCts.Dispose();
  }

  /// <summary>
  /// Applies the description that <see cref="CreateOfferAsync"/> or
  /// <see cref="CreateAnswerAsync"/> returned, then starts ICE gathering. Candidates leave
  /// through <see cref="IceCandidateGenerated"/> from this point, and <see
  /// cref="IceGatheringCompleted"/> ends the trickle.
  /// </summary>
  public async Task SetLocalDescriptionAsync(RTCSessionDescription description, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(description);
    ObjectDisposedException.ThrowIf(_closed, this);
    await _gate.WaitAsync(cancellationToken);
    try
    {
      ObjectDisposedException.ThrowIf(_closed, this);
      if (_agent is null || _localDescription is null)
      {
        throw new InvalidOperationException("Create the local description before applying it.");
      }

      var expectedType = _isOfferer ? RTCSdpType.Offer : RTCSdpType.Answer;
      if (description.Type != expectedType || !SdpParser.Parse(description.Sdp, description.Type).Equals(_localDescription))
      {
        throw new InvalidOperationException("The description to apply must be the one this connection created.");
      }

      if (!_agentStarted)
      {
        _agent.LocalCandidateDiscovered += OnLocalCandidateDiscovered;
        _agent.LocalGatheringCompleted += OnLocalGatheringCompleted;
        await _agent.StartAsync(cancellationToken);
        _agentStarted = true;
      }

      SupplyRemoteCredentialsLocked();
      FlushPendingRemoteCandidatesLocked();
      TryStartConnectLocked();
    }
    finally
    {
      _gate.Release();
    }
  }

  /// <summary>
  /// Applies the peer's description. Candidates that were buffered beforehand are handed to the
  /// agent, and ICE starts once both descriptions exist. The description must be the peer of
  /// this side's role, and only one is accepted: renegotiation and ICE restart are outside this
  /// stack.
  /// </summary>
  public async Task SetRemoteDescriptionAsync(RTCSessionDescription description, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(description);
    ObjectDisposedException.ThrowIf(_closed, this);
    await _gate.WaitAsync(cancellationToken);
    try
    {
      ObjectDisposedException.ThrowIf(_closed, this);
      if (description.Type is not (RTCSdpType.Offer or RTCSdpType.Answer))
      {
        throw new ArgumentException("Only offers and answers carry a data session.", nameof(description));
      }

      if (_remoteDescription is not null)
      {
        throw new InvalidOperationException("A remote description is applied once; this stack supports neither renegotiation nor ICE restart.");
      }

      var expectedType = _isOfferer ? RTCSdpType.Answer : RTCSdpType.Offer;
      if (description.Type != expectedType)
      {
        throw new ArgumentException($"A {description.Type} is not the peer's description for this side.", nameof(description));
      }

      _remoteDescription = SdpParser.Parse(description.Sdp, description.Type);
      SupplyRemoteCredentialsLocked();
      FlushPendingRemoteCandidatesLocked();
      TryStartConnectLocked();
    }
    finally
    {
      _gate.Release();
    }
  }

  internal static (List<(string Host, int Port, string? Username, string? Credential)> Turn, (string Host, int Port)? Stun) ClassifyConfiguredServers(
      IReadOnlyList<RTCIceServer> servers)
  {
    var turn = new List<(string, int, string?, string?)>();
    (string, int)? stun = null;
    foreach (var server in servers)
    {
      foreach (var url in server.Urls)
      {
        if (TurnServerUrl.TryParse(url, out var parsed) && parsed is { UsesTcp: false, UsesTls: false })
        {
          turn.Add((parsed.Host, parsed.Port, server.Username, server.Credential));
        }
        else if (TryParseStunUrl(url, out var host, out var port) && stun is null)
        {
          stun = (host, port);
        }
      }
    }

    return (turn, stun);
  }

  private static bool TryParseStunUrl(string url, out string host, out int port)
  {
    host = string.Empty;
    port = TurnServerUrl.DefaultPort;
    if (!url.StartsWith(StunScheme, StringComparison.Ordinal))
    {
      return false;
    }

    var rest = url.AsSpan(StunScheme.Length);
    var queryStart = rest.IndexOf('?');
    if (queryStart >= 0 && !rest[(queryStart + 1)..].Equals("transport=udp", StringComparison.Ordinal))
    {
      return false;
    }

    var authority = queryStart < 0 ? rest : rest[..queryStart];
    if (authority.Length == 0)
    {
      return false;
    }

    if (authority[0] == '[')
    {
      var close = authority.IndexOf(']');
      if (close < 0)
      {
        return false;
      }

      host = authority[1..close].ToString();
      var afterBracket = authority[(close + 1)..];
      return afterBracket.Length == 0
        || (afterBracket[0] == ':' && TryPort(afterBracket[1..], out port));
    }

    var portStart = authority.IndexOf(':');
    if (portStart < 0)
    {
      host = authority.ToString();
      return true;
    }

    host = authority[..portStart].ToString();
    return TryPort(authority[(portStart + 1)..], out port);
  }

  private static bool TryPort(ReadOnlySpan<char> value, out int port)
  {
    port = 0;
    if (value.Length == 0 || value.Length > 5)
    {
      return false;
    }

    foreach (var c in value)
    {
      if (!char.IsAsciiDigit(c))
      {
        return false;
      }
    }

    return int.TryParse(value, out port) && port is > 0 and <= ushort.MaxValue;
  }

  private void ApplyRemoteCandidateLocked(RTCIceCandidate candidate)
  {
    var remote = _remoteDescription;
    var agent = _agent;
    if (remote is null || agent is null)
    {
      return;
    }

    // JSEP discards a candidate whose ufrag names a different ICE session than the applied
    // description.
    if (candidate.UsernameFragment is { Length: > 0 } ufrag && !ufrag.Equals(remote.IceUfrag, StringComparison.Ordinal))
    {
      return;
    }

    // Syntax was validated on arrival, so a failure here belongs to a candidate that bypassed
    // the door and is dropped with the rest of the untrusted input.
    if (!IceCandidateParser.TryParse(candidate.Candidate, out var parsed, out _))
    {
      return;
    }

    agent.AddRemoteCandidates([parsed], remote.IceUfrag, remote.IcePwd);
  }

  private bool CanApplyRemoteLocked() => _agentStarted && _agent is not null && _remoteDescription is not null;

  private async Task ConnectAndTransportAsync()
  {
    try
    {
      var agent = _agent!;
      await agent.Completion.WaitAsync(_lifetimeCts.Token);
      var transport = agent.OpenSelectedPair()
          ?? throw new InvalidOperationException("ICE concluded without a selected pair.");

      // The active side is the DTLS client; the setup attribute carried that decision over the
      // wire, so no proxy can invert it.
      var dtlsRole = _localDescription!.Setup == SdpSetupRole.Active ? DtlsRole.Client : DtlsRole.Server;
      _dtls = new RTCDtlsTransport(dtlsRole, _localCertificate!, _remoteDescription!.Fingerprint, transport);
      await _dtls.ConnectAsync(_lifetimeCts.Token);

      var remoteMaximumMessageSize = _remoteDescription.MaxMessageSize is 0 or > uint.MaxValue
          ? uint.MaxValue
          : (uint)_remoteDescription.MaxMessageSize;
      _sctp = new RTCSctpTransport(dtlsRole, _dtls, SctpPort, _remoteDescription.SctpPort, remoteMaximumMessageSize);
      _sctp.DataChannelReceived += channel => Raise(() => DataChannelReceived?.Invoke(channel));
      await _sctp.ConnectAsync(_lifetimeCts.Token);

      SetState(RTCPeerConnectionState.Connected);
    }
    catch (Exception ex) when (ex is not OperationCanceledException || !_lifetimeCts.IsCancellationRequested)
    {
      SetState(RTCPeerConnectionState.Failed);
    }
  }

  private IceAgent CreateAgent(IceRole role, IPEndPoint? stunServer, List<TurnServer> turnServers)
  {
    return new IceAgent(role, stunServer, _configuration.IncludeLoopbackCandidates, turnServers: turnServers.Count > 0 ? turnServers : null);
  }

  private void DrainEventQueue()
  {
    // Reset before draining: a Post that races this reset schedules its own drainer, so an
    // enqueue can never be stranded behind a stale scheduled flag.
    Interlocked.Exchange(ref _drainScheduled, 0);
    while (_eventQueue.TryDequeue(out var raise))
    {
      Raise(raise);
    }
  }

  private void FlushPendingRemoteCandidatesLocked()
  {
    if (!CanApplyRemoteLocked())
    {
      return;
    }

    foreach (var candidate in _pendingRemoteCandidates)
    {
      ApplyRemoteCandidateLocked(candidate);
    }

    _pendingRemoteCandidates.Clear();

    if (_pendingEndOfCandidates)
    {
      _pendingEndOfCandidates = false;
      _agent!.EndRemoteCandidates();
    }
  }

  private void OnLocalCandidateDiscovered(IceCandidate candidate)
  {
    var local = Volatile.Read(ref _localDescription);
    if (local is null)
    {
      return;
    }

    // The mid is the one this side's own description carries. An answer copies the offerer's mid,
    // so an event that claimed the constant would not match the SDP the peer just accepted.
    Post(() => IceCandidateGenerated?.Invoke(new RTCIceCandidate(candidate.ToString(), local.Mid, 0, local.IceUfrag)));
  }

  private void OnLocalGatheringCompleted()
  {
    Post(() => IceGatheringCompleted?.Invoke());
  }

  private void Post(Action raise)
  {
    // Events leave through a queue drained off the gate so a subscriber that calls back into
    // this connection, such as closing on a state change, cannot deadlock on it. The single
    // drainer preserves order.
    _eventQueue.Enqueue(raise);
    if (Interlocked.Exchange(ref _drainScheduled, 1) == 0)
    {
      Task.Run(DrainEventQueue);
    }
  }

  private void Raise(Action raise)
  {
    try
    {
      raise();
    }
    catch (Exception)
    {
      // A faulty subscriber must not tear down the connection or deafen the candidate trickle.
    }
  }

  private async Task<IPEndPoint?> ResolveAsync(string host, int port, CancellationToken cancellationToken)
  {
    try
    {
      var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
      var address = Array.Find(addresses, a => a.AddressFamily == AddressFamily.InterNetwork)
        ?? Array.Find(addresses, a => a.AddressFamily == AddressFamily.InterNetworkV6);
      return address is null ? null : new IPEndPoint(address, port);
    }
    catch (SocketException)
    {
      // A server that will not resolve is dropped like a dead STUN server: candidates from the
      // rest, including host candidates, still describe the session.
      return null;
    }
  }

  private async Task<(IPEndPoint? Stun, List<TurnServer> TurnServers)> ResolveIceEndpointsAsync(CancellationToken cancellationToken)
  {
    var (turnTargets, stunTarget) = ClassifyConfiguredServers(_configuration.IceServers);

    var turnServers = new List<TurnServer>();
    foreach (var (host, port, username, credential) in turnTargets)
    {
      if (await ResolveAsync(host, port, cancellationToken) is { } relay)
      {
        turnServers.Add(new TurnServer(relay, username, credential));
      }
    }

    IPEndPoint? stunServer = stunTarget is { } stun ? await ResolveAsync(stun.Host, stun.Port, cancellationToken) : null;
    return (stunServer, turnServers);
  }

  private void SetState(RTCPeerConnectionState next)
  {
    while (true)
    {
      var current = Volatile.Read(ref _state);
      if (current == (int)next || current == (int)RTCPeerConnectionState.Closed)
      {
        return;
      }

      if (Interlocked.CompareExchange(ref _state, (int)next, current) != current)
      {
        continue;
      }

      Post(() => ConnectionStateChange?.Invoke(next));
      return;
    }
  }

  // The peer's ICE credentials come from its description, not from its candidates, so checks can
  // authenticate even when every signaled candidate was refused at the door.
  private void SupplyRemoteCredentialsLocked()
  {
    if (_agent is { } agent && _remoteDescription is { } remote)
    {
      agent.SetRemoteCredentials(remote.IceUfrag, remote.IcePwd);
    }
  }

  private void TryStartConnectLocked()
  {
    if (_connectStarted || _closed || !_agentStarted || _localDescription is null || _remoteDescription is null)
    {
      return;
    }

    _connectStarted = true;
    SetState(RTCPeerConnectionState.Connecting);
    _connectTask = ConnectAndTransportAsync();
  }
}
