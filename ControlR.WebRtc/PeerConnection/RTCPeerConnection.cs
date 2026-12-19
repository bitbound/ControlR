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
/// the browser, <see cref="CreateDataChannel"/> requires the connection first rather than
/// queueing channels, and a null candidate to <see cref="AddIceCandidateAsync"/> is the
/// end-of-candidates signal. `turns:` and `transport=tcp` servers are skipped: the TURN client
/// dials UDP only.
/// </summary>
public sealed class RTCPeerConnection : IAsyncDisposable
{
  private const string DataMid = "data";
  private const ushort SctpPort = 5000;
  private const string StunScheme = "stun:";

  private readonly RTCConfiguration _configuration;
  private readonly SemaphoreSlim _gate = new(1, 1);
  private readonly List<RTCIceCandidate> _pendingRemoteCandidates = [];
  private IceAgent? _agent;
  private bool _agentStarted;
  private bool _closed;
  private bool _connectStarted;
  private Task? _connectTask;
  private RTCDtlsTransport? _dtls;
  private bool _isOfferer;
  private CancellationTokenSource _lifetimeCts = new();
  private DataSessionSdp? _localDescription;
  private RTCCertificate? _localCertificate;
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

  public RTCPeerConnectionState ConnectionState => (RTCPeerConnectionState)Volatile.Read(ref _state);

  /// <summary>
  /// Applies one remote candidate, or the end-of-candidates signal when <paramref name="candidate"/>
  /// is null. Candidates that arrive before the remote description are buffered.
  /// </summary>
  public async Task AddIceCandidateAsync(RTCIceCandidate? candidate, CancellationToken cancellationToken = default)
  {
    ObjectDisposedException.ThrowIf(_closed, this);
    await _gate.WaitAsync(cancellationToken);
    try
    {
      if (candidate is null)
      {
        _agent?.EndRemoteCandidates();
        return;
      }

      if (_agent is null || !_agentStarted || _remoteDescription is null)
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
    await _gate.WaitAsync(cancellationToken);
    try
    {
      if (_remoteDescription is null || _isOfferer || _localDescription is not null || ConnectionState != RTCPeerConnectionState.New)
      {
        throw new InvalidOperationException("An answer is created only after the offerer's description is set on a fresh connection.");
      }

      _localCertificate = RTCCertificate.GenerateCertificate();
      _agent = await CreateAgentAsync(IceRole.Controlled, cancellationToken);
      _localDescription = new DataSessionSdp
      {
        Fingerprint = _localCertificate.Fingerprint,
        IceOptions = _remoteDescription.IceOptions?.Contains("trickle", StringComparer.Ordinal) == true ? ["trickle"] : null,
        IcePwd = _agent.LocalPassword,
        IceUfrag = _agent.LocalUsernameFragment,
        MaxMessageSize = _remoteDescription.MaxMessageSize == 0
            ? DataSessionSdp.DefaultMaxMessageSize
            : Math.Min(_remoteDescription.MaxMessageSize, DataSessionSdp.DefaultMaxMessageSize),
        Mid = _remoteDescription.Mid,
        Setup = SdpSetupRole.Passive,
        SctpPort = SctpPort,
        TlsId = _remoteDescription.TlsId is null ? null : DataSessionSdp.GenerateTlsId(),
      };

      return new RTCSessionDescription(RTCSdpType.Answer, SdpSerializer.Serialize(_localDescription));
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
  public RTCDataChannel CreateDataChannel(string label, string? protocol = null)
  {
    if (ConnectionState != RTCPeerConnectionState.Connected)
    {
      throw new InvalidOperationException($"A data channel needs a Connected connection, but the state is {ConnectionState}.");
    }

    return _sctp!.CreateDataChannel(label, protocol);
  }

  public async Task<RTCSessionDescription> CreateOfferAsync(CancellationToken cancellationToken = default)
  {
    ObjectDisposedException.ThrowIf(_closed, this);
    await _gate.WaitAsync(cancellationToken);
    try
    {
      if (_localDescription is not null || ConnectionState != RTCPeerConnectionState.New)
      {
        throw new InvalidOperationException("An offer is created once on a fresh connection.");
      }

      _isOfferer = true;
      _localCertificate = RTCCertificate.GenerateCertificate();
      _agent = await CreateAgentAsync(IceRole.Controlling, cancellationToken);
      _localDescription = new DataSessionSdp
      {
        Fingerprint = _localCertificate.Fingerprint,
        IceOptions = ["trickle"],
        IcePwd = _agent.LocalPassword,
        IceUfrag = _agent.LocalUsernameFragment,
        Mid = DataMid,
        Setup = SdpSetupRole.Active,
        SctpPort = SctpPort,
        TlsId = DataSessionSdp.GenerateTlsId(),
      };

      return new RTCSessionDescription(RTCSdpType.Offer, SdpSerializer.Serialize(_localDescription));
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
  /// through <see cref="IceCandidateGenerated"/> from this point.
  /// </summary>
  public async Task SetLocalDescriptionAsync(RTCSessionDescription description, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(description);
    ObjectDisposedException.ThrowIf(_closed, this);
    await _gate.WaitAsync(cancellationToken);
    try
    {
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
        await _agent.StartAsync(cancellationToken);
        _agentStarted = true;
        FlushPendingRemoteCandidatesLocked();
      }

      TryStartConnectLocked();
    }
    finally
    {
      _gate.Release();
    }
  }

  /// <summary>
  /// Applies the peer's description. Candidates that were buffered beforehand are handed to the
  /// agent, and ICE starts once both descriptions exist.
  /// </summary>
  public async Task SetRemoteDescriptionAsync(RTCSessionDescription description, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(description);
    ObjectDisposedException.ThrowIf(_closed, this);
    await _gate.WaitAsync(cancellationToken);
    try
    {
      if (description.Type is not (RTCSdpType.Offer or RTCSdpType.Answer))
      {
        throw new ArgumentException("Only offers and answers carry a data session.", nameof(description));
      }

      _remoteDescription = SdpParser.Parse(description.Sdp, description.Type);
      if (_agentStarted)
      {
        FlushPendingRemoteCandidatesLocked();
      }

      TryStartConnectLocked();
    }
    finally
    {
      _gate.Release();
    }
  }

  private void ApplyRemoteCandidateLocked(RTCIceCandidate candidate)
  {
    if (_remoteDescription is null)
    {
      _pendingRemoteCandidates.Add(candidate);
      return;
    }

    // JSEP discards a candidate whose ufrag names a different ICE session than the applied
    // description.
    if (candidate.UsernameFragment is { Length: > 0 } ufrag && !ufrag.Equals(_remoteDescription.IceUfrag, StringComparison.Ordinal))
    {
      return;
    }

    if (!IceCandidateParser.TryParse(candidate.Candidate, out var parsed, out var error))
    {
      throw new ArgumentException(error, nameof(candidate));
    }

    _agent!.AddRemoteCandidates([parsed], _remoteDescription.IceUfrag, _remoteDescription.IcePwd);
  }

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

  private async Task<IceAgent> CreateAgentAsync(IceRole role, CancellationToken cancellationToken)
  {
    IPEndPoint? stunServer = null;
    var turnServers = new List<TurnServer>();
    foreach (var server in _configuration.IceServers)
    {
      foreach (var url in server.Urls)
      {
        if (TurnServerUrl.TryParse(url, out var parsed) && parsed is { UsesTcp: false, UsesTls: false })
        {
          if (await ResolveAsync(parsed.Host, parsed.Port, cancellationToken) is { } relay)
          {
            turnServers.Add(new TurnServer(relay, server.Username, server.Credential));
          }
        }
        else if (TryParseStunUrl(url, out var host, out var port) && stunServer is null)
        {
          stunServer = await ResolveAsync(host, port, cancellationToken);
        }
      }
    }

    return new IceAgent(role, stunServer, _configuration.IncludeLoopbackCandidates, turnServers: turnServers.Count > 0 ? turnServers : null);
  }

  private void FlushPendingRemoteCandidatesLocked()
  {
    foreach (var candidate in _pendingRemoteCandidates)
    {
      ApplyRemoteCandidateLocked(candidate);
    }

    _pendingRemoteCandidates.Clear();
  }

  private void OnLocalCandidateDiscovered(IceCandidate candidate)
  {
    var local = Volatile.Read(ref _localDescription);
    if (local is null)
    {
      return;
    }

    Raise(() => IceCandidateGenerated?.Invoke(new RTCIceCandidate(candidate.ToString(), DataMid, 0, local.IceUfrag)));
  }

  private static async Task<IPEndPoint?> ResolveAsync(string host, int port, CancellationToken cancellationToken)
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

  private void SetState(RTCPeerConnectionState next)
  {
    var previous = Interlocked.CompareExchange(ref _state, (int)next, Volatile.Read(ref _state));
    if (previous != (int)next)
    {
      Raise(() => ConnectionStateChange?.Invoke(next));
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
}
