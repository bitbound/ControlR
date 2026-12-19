using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ControlR.WebRtc.Sdp;

namespace ControlR.WebRtc.Dtls;

// DTLS 1.2 over one datagram channel, the RFC 6347 handshake with its cookie exchange and retransmission and then encrypted application datagrams.
// The peer is bound to the certificate fingerprint its SDP carried.
public sealed class RTCDtlsTransport : IAsyncDisposable
{

  // Leaves room for the IP, UDP, record, and handshake headers inside a datagram of that size.
  internal const int DefaultMaxHandshakeFragmentLength = 1100;

  // RFC 8261 section 5 caps the path MTU at 1200 bytes when the DF bit cannot be controlled.
  private const int MaxDatagramLength = 1200;

  private static readonly TimeSpan _defaultHandshakeTimeout = TimeSpan.FromSeconds(30);
  private static readonly TimeSpan _defaultRetransmissionInterval = TimeSpan.FromSeconds(1);

  // RFC 6347 section 4.2.4 has the sender of the last flight answer retransmits for twice the
  // default MSL of RFC 793, which is two minutes, so the window is four.
  private static readonly TimeSpan _lastFlightResponseWindow = TimeSpan.FromMinutes(4);
  private static readonly TimeSpan _maxRetransmissionInterval = TimeSpan.FromSeconds(60);

  private readonly CancellationTokenSource _closed = new();
  private readonly IDtlsDatagramTransport _datagrams;
  private readonly DtlsSeenRecords _epochZeroSeen = new();
  private readonly object _gate = new();
  private readonly DtlsHandshake _handshake;
  private readonly TaskCompletionSource _handshakeComplete = new(TaskCreationOptions.RunContinuationsAsynchronously);
  private readonly TimeSpan _handshakeTimeout;
  private readonly TimeSpan _initialRetransmissionInterval;
  private readonly int _maxHandshakeFragmentLength;
  private readonly ulong[] _nextWriteSequence = new ulong[2];
  private readonly DtlsRecordCipher?[] _readCiphers = new DtlsRecordCipher?[2];
  private readonly DtlsRole _role;
  private readonly DtlsRecordCipher?[] _writeCiphers = new DtlsRecordCipher?[2];

  private DateTimeOffset _connectedAt;
  private byte[] _decodeBuffer = new byte[256];
  private int _disposed;
  private int _flightSends;
  private DtlsFlight? _lastFlight;
  private byte[] _outboundBuffer = new byte[MaxDatagramLength];
  private DtlsFlight? _pendingFlight;
  private int _pendingFlightGeneration;

  // A struct, so the field must not be readonly. Mark would then mutate a copy and the window would never move.
  private DtlsReplayWindow _replayWindow = new();
  private TimeSpan _retransmissionInterval;
  private Task? _retransmitTask;
  private int _started;
  private RTCDtlsTransportState _state = RTCDtlsTransportState.New;

  public RTCDtlsTransport(
      DtlsRole role,
      RTCCertificate localCertificate,
      SdpFingerprint? remoteFingerprint,
      IDtlsDatagramTransport datagramTransport,
      TimeSpan? initialRetransmissionInterval = null,
      TimeSpan? handshakeTimeout = null)
      : this(role, localCertificate, remoteFingerprint, datagramTransport, initialRetransmissionInterval, handshakeTimeout, DefaultMaxHandshakeFragmentLength)
  {
  }

  internal RTCDtlsTransport(
      DtlsRole role,
      RTCCertificate localCertificate,
      SdpFingerprint? remoteFingerprint,
      IDtlsDatagramTransport datagramTransport,
      TimeSpan? initialRetransmissionInterval,
      TimeSpan? handshakeTimeout,
      int maxHandshakeFragmentLength)
  {
    ArgumentNullException.ThrowIfNull(localCertificate);
    ArgumentNullException.ThrowIfNull(datagramTransport);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxHandshakeFragmentLength);
    // An epoch 1 handshake record carries the AEAD overhead too, and one record is never split
    // across datagrams, so the fragment bound has to leave room for it.
    ArgumentOutOfRangeException.ThrowIfGreaterThan(
        DtlsRecordCodec.HeaderLength
        + DtlsHandshakeCodec.HeaderLength
        + DtlsRecordCipher.ExplicitNonceLength
        + DtlsRecordCipher.TagLength
        + maxHandshakeFragmentLength,
        MaxDatagramLength);
    _role = role;
    _datagrams = datagramTransport;
    _handshake = role == DtlsRole.Client
        ? new DtlsClientHandshake(localCertificate, remoteFingerprint)
        : new DtlsServerHandshake(localCertificate, remoteFingerprint);
    _maxHandshakeFragmentLength = maxHandshakeFragmentLength;
    _initialRetransmissionInterval = initialRetransmissionInterval ?? _defaultRetransmissionInterval;
    ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_initialRetransmissionInterval, TimeSpan.Zero);
    _retransmissionInterval = _initialRetransmissionInterval;
    _handshakeTimeout = handshakeTimeout ?? _defaultHandshakeTimeout;
    ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_handshakeTimeout, TimeSpan.Zero);
    _datagrams.DatagramReceived += OnDatagramReceived;
  }

  // Fires for each decrypted application datagram. A throwing subscriber ends the delivery of
  // that datagram but neither the association nor the datagrams after it.
  public event Action<ReadOnlyMemory<byte>>? DatagramReceived;

  public X509Certificate2? RemoteCertificate
  {
    get
    {
      lock (_gate)
      {
        return _handshake.RemoteCertificate;
      }
    }
  }
  public RTCDtlsTransportState State
  {
    get
    {
      lock (_gate)
      {
        return _state;
      }
    }
  }

  // Runs the handshake to completion. A client sends its first flight here, and a server starts
  // listening for the peer's.
  public async Task ConnectAsync(CancellationToken cancellationToken = default)
  {
    if (Interlocked.Exchange(ref _started, 1) != 0)
    {
      throw new InvalidOperationException("The DTLS handshake was already started on this transport.");
    }

    lock (_gate)
    {
      if (_state != RTCDtlsTransportState.New)
      {
        throw new InvalidOperationException("The DTLS transport was closed before the handshake started.");
      }

      _state = RTCDtlsTransportState.Connecting;
      try
      {
        if (_handshake.Start(_maxHandshakeFragmentLength) is { } firstFlight)
        {
          SendFlightLocked(firstFlight);
        }
      }
      catch (Exception exception)
      {
        // The connect wait is already armed on the completion source, so a first flight that never
        // left this endpoint has to fail it here or the caller waits out the whole handshake timeout.
        FailLocked(new DtlsException("The DTLS transport failed while sending its first flight.", exception));
        throw;
      }
    }

    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    var expired = Task.Delay(_handshakeTimeout, timeout.Token);
    if (await Task.WhenAny(_handshakeComplete.Task, expired).ConfigureAwait(false) == expired)
    {
      lock (_gate)
      {
        // A handshake that completed as the wait ended stays complete.
        if (!_handshakeComplete.Task.IsCompleted)
        {
          FailLocked(cancellationToken.IsCancellationRequested
              ? new OperationCanceledException("The DTLS handshake was canceled by the caller.", cancellationToken)
              : new DtlsException($"The DTLS handshake did not complete within {_handshakeTimeout}."));
        }
      }
    }

    timeout.Cancel();
    await _handshakeComplete.Task.ConfigureAwait(false);
  }

  // Sends close_notify when the handshake had completed, then releases the datagram channel.
  public async ValueTask DisposeAsync()
  {
    if (Interlocked.Exchange(ref _disposed, 1) != 0)
    {
      return;
    }

    Task? retransmit;
    lock (_gate)
    {
      if (_state == RTCDtlsTransportState.Connected)
      {
        try
        {
          SendAlertLocked(DtlsAlert.CloseNotify);
        }
        catch (Exception)
        {
          // A dead channel must not skip the rest of the disposal.
        }
      }

      retransmit = _retransmitTask;
      _pendingFlight = null;
      _pendingFlightGeneration++;
      _state = RTCDtlsTransportState.Closed;
      foreach (var cipher in _readCiphers)
      {
        cipher?.Dispose();
      }

      foreach (var cipher in _writeCiphers)
      {
        cipher?.Dispose();
      }

      _handshake.ClearSecrets();
      CryptographicOperations.ZeroMemory(_decodeBuffer);
      CryptographicOperations.ZeroMemory(_outboundBuffer);
      _handshakeComplete.TrySetException(new DtlsException("The DTLS transport was closed before the handshake completed."));
    }

    await _closed.CancelAsync().ConfigureAwait(false);
    _datagrams.DatagramReceived -= OnDatagramReceived;
    _datagrams.Dispose();
    if (retransmit is not null)
    {
      try
      {
        await retransmit.ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
      }
    }

    _closed.Dispose();
  }

  // Sends one application datagram. Lengths beyond the path MTU rely on IP fragmentation, which
  // RFC 6347 section 4.1.1.1 requires a DTLS implementation to support.
  public void Send(ReadOnlySpan<byte> datagram)
  {
    ArgumentOutOfRangeException.ThrowIfGreaterThan(datagram.Length, DtlsRecordCodec.MaxPlaintextLength);
    lock (_gate)
    {
      if (_state != RTCDtlsTransportState.Connected)
      {
        throw new InvalidOperationException("Application data can be sent only after the DTLS handshake completes.");
      }

      TransmitRecordLocked(new DtlsOutboundRecord(DtlsContentType.ApplicationData, 1, datagram.ToArray()));
    }
  }

  private static int RecordLength(DtlsOutboundRecord record)
  {
    var protection = record.Epoch == 0 ? 0 : DtlsRecordCipher.ExplicitNonceLength + DtlsRecordCipher.TagLength;
    return DtlsRecordCodec.HeaderLength + protection + record.Payload.Length;
  }

  private void ApplyStepLocked(DtlsHandshakeStep step, ref bool resendRequested)
  {
    if (step.Alert is { } alert)
    {
      SendAlertLocked(alert);
    }

    if (step.Flight is not null)
    {
      SendFlightLocked(step.Flight);
    }
    else if (step.ResendLastFlight)
    {
      resendRequested = true;
    }

    if (step.IsComplete)
    {
      CompleteHandshakeLocked();
    }
  }

  private void ArmRetransmissionTimerLocked()
  {
    var generation = ++_pendingFlightGeneration;
    _retransmitTask = RetransmitAsync(generation, _retransmissionInterval, _closed.Token);
  }

  private void CloseLocked(Exception reason)
  {
    if (_state is RTCDtlsTransportState.Closed or RTCDtlsTransportState.Failed)
    {
      return;
    }

    _pendingFlight = null;
    _pendingFlightGeneration++;
    _state = RTCDtlsTransportState.Closed;
    _handshake.ClearSecrets();
    _handshakeComplete.TrySetException(reason);
  }

  private void CompleteHandshakeLocked()
  {
    _connectedAt = DateTimeOffset.UtcNow;
    _pendingFlight = null;
    _pendingFlightGeneration++;
    _state = RTCDtlsTransportState.Connected;
    _handshakeComplete.TrySetResult();
  }

  private void EnsureOutboundCapacity(int length)
  {
    if (_outboundBuffer.Length < length)
    {
      Array.Resize(ref _outboundBuffer, length);
    }
  }

  private void FailHandshakeLocked(DtlsHandshakeException exception)
  {
    // RFC 5246 section 7.2.2 sends the fatal alert before the connection state is destroyed.
    try
    {
      SendAlertLocked(new DtlsAlert(DtlsAlertLevel.Fatal, exception.Alert.Description));
    }
    catch (Exception)
    {
      // A dead channel must not keep the failure from being recorded.
    }

    FailLocked(new DtlsException(exception.Message, exception));
  }

  private void FailLocked(Exception reason)
  {
    if (_state is RTCDtlsTransportState.Closed or RTCDtlsTransportState.Failed)
    {
      return;
    }

    _pendingFlight = null;
    _pendingFlightGeneration++;
    _state = RTCDtlsTransportState.Failed;
    _handshake.ClearSecrets();
    _handshakeComplete.TrySetException(reason);
  }

  private void HandleAlertLocked(ReadOnlySpan<byte> payload)
  {
    // Alerts arrive as 2-byte messages, and one record may carry several of them.
    while (payload.Length >= 2)
    {
      if (!DtlsAlert.TryParse(payload[..2], out var alert))
      {
        return;
      }

      if (alert.Description == DtlsAlertDescription.CloseNotify)
      {
        CloseLocked(new DtlsException("The peer closed the DTLS association."));
        return;
      }

      if (alert.IsFatal)
      {
        FailLocked(new DtlsException($"The peer aborted the DTLS association with a fatal {alert.Description} alert."));
        return;
      }

      payload = payload[2..];
    }
  }

  private void HandleHandshakeLocked(ReadOnlyMemory<byte> payload, ulong recordSequence, ref bool resendRequested)
  {
    var remaining = payload;
    while (!remaining.IsEmpty && DtlsHandshakeCodec.TryRead(remaining, recordSequence, out var fragment, out var consumed))
    {
      remaining = remaining[consumed..];
      ApplyStepLocked(_handshake.HandleFragment(fragment, _maxHandshakeFragmentLength), ref resendRequested);
    }
  }

  private void HandleRecordLocked(DtlsRecord record, ref List<ReadOnlyMemory<byte>>? delivered, ref bool resendRequested)
  {
    if (record.Epoch >= _readCiphers.Length)
    {
      return;
    }

    // RFC 6347 section 4.1.2.1 ties the MAC to the on-the-wire version, so only a plaintext record may be labelled 1.0.
    if (record.Epoch != 0 && record.Version != DtlsVersion.Dtls12)
    {
      return;
    }

    var payload = record.Fragment;
    if (record.Epoch == 0)
    {
      // RFC 6347 section 4.1.2.7: no MAC protects an epoch 0 record, so anyone on the path can forge
      // an alert. Acting on one would tear down the association at the attacker's choosing, at any
      // point in or after the handshake.
      if (record.Type == DtlsContentType.Alert)
      {
        return;
      }

      // No MAC authenticates an epoch 0 record, so it may repeat-check but never move a window edge.
      if (!_epochZeroSeen.IsNew(record.SequenceNumber))
      {
        return;
      }

      _epochZeroSeen.Add(record.SequenceNumber);
    }
    else
    {
      if (!_replayWindow.IsEligible(record.SequenceNumber))
      {
        return;
      }

      // A server decrypts the peer's Finished before it ever sends an encrypted record of its own.
      InstallKeysLocked();
      if (_readCiphers[record.Epoch] is not { } cipher)
      {
        return;
      }

      var bodyLength = payload.Length - DtlsRecordCipher.ExplicitNonceLength - DtlsRecordCipher.TagLength;

      // A protected record larger than the 2^14 plaintext ceiling of RFC 6347 section 4.1 can never
      // authenticate, and dropping it before the resize keeps an unauthenticated sender from driving
      // the decode buffer up on every record.
      if (bodyLength < 0 || bodyLength > DtlsRecordCodec.MaxPlaintextLength)
      {
        return;
      }

      if (_decodeBuffer.Length < bodyLength)
      {
        Array.Resize(ref _decodeBuffer, Math.Min(DtlsRecordCodec.MaxPlaintextLength, Math.Max(bodyLength, _decodeBuffer.Length * 2)));
      }

      if (!cipher.TryUnprotect(record.AuthenticationSequence, record.Type, payload.Span, _decodeBuffer, out var plaintextLength))
      {
        return;
      }

      // RFC 6347 section 4.1.2.6 advances the replay window only once the record has authenticated.
      _replayWindow.Mark(record.SequenceNumber);
      payload = _decodeBuffer.AsMemory(0, plaintextLength);
    }

    switch (record.Type)
    {
      case DtlsContentType.Handshake:
        HandleHandshakeLocked(payload, record.SequenceNumber, ref resendRequested);
        break;
      case DtlsContentType.Alert:
        HandleAlertLocked(payload.Span);
        break;
      case DtlsContentType.ApplicationData when record.Epoch == 1:
        // RFC 6347 section 4.1 forbids data before the first handshake completes.
        if (_state == RTCDtlsTransportState.Connected)
        {
          (delivered ??= []).Add(payload.ToArray());
        }
        else if (_pendingFlight is not null)
        {
          // RFC 6347 section 4.2.4 treats data ahead of the peer's Finished as evidence that the final flight was lost.
          ArmRetransmissionTimerLocked();
          TransmitFlightLocked(_pendingFlight);
        }

        break;
    }
  }

  private void InstallKeysLocked()
  {
    if (_handshake.Keys is not { } keys)
    {
      return;
    }

    _writeCiphers[1] ??= _role == DtlsRole.Client ? keys.ClientWriteCipher : keys.ServerWriteCipher;
    _readCiphers[1] ??= _role == DtlsRole.Client ? keys.ServerWriteCipher : keys.ClientWriteCipher;
  }

  private void OnDatagramReceived(ReadOnlyMemory<byte> datagram)
  {
    List<ReadOnlyMemory<byte>>? delivered = null;
    lock (_gate)
    {
      if (_state is not (RTCDtlsTransportState.Connecting or RTCDtlsTransportState.Connected))
      {
        return;
      }

      var resendRequested = false;
      try
      {
        var remaining = datagram;
        var sendsBefore = _flightSends;
        while (!remaining.IsEmpty && DtlsRecordCodec.TryRead(remaining, out var record, out var consumed))
        {
          remaining = remaining[consumed..];
          HandleRecordLocked(record, ref delivered, ref resendRequested);
          if (_state is not (RTCDtlsTransportState.Connecting or RTCDtlsTransportState.Connected))
          {
            // A close_notify ends processing here. Data decrypted before it is still delivered.
            break;
          }
        }

        // RFC 6347 section 4.2.4 gives one retransmitted flight one retransmission, unless it produced a new flight.
        if (resendRequested
            && sendsBefore == _flightSends
            && _state is (RTCDtlsTransportState.Connecting or RTCDtlsTransportState.Connected)
            && _lastFlight is not null
            && ShouldAnswerRetransmissionLocked())
        {
          TransmitFlightLocked(_lastFlight);
          if (ReferenceEquals(_lastFlight, _pendingFlight))
          {
            ArmRetransmissionTimerLocked();
          }
        }
      }
      catch (DtlsHandshakeException exception)
      {
        FailHandshakeLocked(exception);
      }
      catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
      {
        FailLocked(new DtlsException("The datagram channel under the DTLS transport failed.", exception));
      }
      catch (Exception exception)
      {
        // An exception must not escape into the channel's receive loop, which would end delivery.
        FailLocked(new DtlsException("The DTLS transport failed while processing a datagram.", exception));
      }
    }

    if (delivered is null)
    {
      return;
    }

    foreach (var applicationDatagram in delivered)
    {
      try
      {
        DatagramReceived?.Invoke(applicationDatagram);
      }
      catch (Exception)
      {
        // RFC 6347 section 4.1.2.7 keeps the association alive through bad input, and a faulty
        // subscriber is no reason to end it either.
      }
    }
  }

  private async Task RetransmitAsync(int generation, TimeSpan interval, CancellationToken cancellationToken)
  {
    try
    {
      while (true)
      {
        await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
          // A newer flight or a state change disarms this timer.
          if (generation != _pendingFlightGeneration || _pendingFlight is null)
          {
            return;
          }

          TransmitFlightLocked(_pendingFlight);

          // RFC 6347 section 4.2.4.1 doubles the timer at each retransmission, up to 60 seconds.
          _retransmissionInterval = interval = interval >= _maxRetransmissionInterval
              ? interval
              : TimeSpan.FromTicks(Math.Min(_maxRetransmissionInterval.Ticks, interval.Ticks * 2));
        }
      }
    }
    catch (OperationCanceledException)
    {
    }
    catch (Exception exception)
    {
      // Retransmission fails the association on any exception, matching the receive path's rule.
      lock (_gate)
      {
        FailLocked(new DtlsException("The DTLS transport failed while retransmitting.", exception));
      }
    }
  }

  private void SendAlertLocked(DtlsAlert alert)
  {
    // RFC 5246 section 7.2 sends close_notify under the newest cipher state this side has reached.
    var epoch = (ushort)(_writeCiphers[1] is null ? 0 : 1);
    TransmitRecordLocked(new DtlsOutboundRecord(DtlsContentType.Alert, epoch, alert.Encode()));
  }

  private void SendFlightLocked(DtlsFlight flight)
  {
    InstallKeysLocked();
    TransmitFlightLocked(flight);
    _flightSends++;
    _lastFlight = flight;

    // RFC 6347 section 4.2.4 gives a timer only to a flight that awaits the peer's answer.
    _pendingFlight = null;
    _pendingFlightGeneration++;
    if (flight.ExpectsReply)
    {
      // RFC 6347 section 4.2.4.1 returns the timer to its initial value once a transmission goes through. A new flight means the peer answered.
      _retransmissionInterval = _initialRetransmissionInterval;
      _pendingFlight = flight;
      ArmRetransmissionTimerLocked();
    }
  }

  private bool ShouldAnswerRetransmissionLocked()
  {
    // RFC 6347 section 4.2.4 answers a retransmitted peer flight while waiting.
    // After the handshake only the last-flight sender answers, for twice the MSL.
    return _pendingFlight is not null
        || (_handshake.IsComplete
            && _role == DtlsRole.Server
            && DateTimeOffset.UtcNow - _connectedAt < _lastFlightResponseWindow);
  }

  private void TransmitFlightLocked(DtlsFlight flight)
  {
    if (flight.FirstRecordSequence is ulong first && first > _nextWriteSequence[0])
    {
      // RFC 6347 section 4.2.1 has a reply sent without state continue the record sequence of the ClientHello it answers.
      _nextWriteSequence[0] = first;
    }

    var length = 0;
    foreach (var record in flight.Records)
    {
      var recordLength = RecordLength(record);
      if (length > 0 && length + recordLength > MaxDatagramLength)
      {
        _datagrams.Send(_outboundBuffer.AsSpan(0, length));
        length = 0;
      }

      EnsureOutboundCapacity(length + recordLength);
      length += WriteRecordLocked(_outboundBuffer.AsSpan(length), record);
    }

    if (length > 0)
    {
      _datagrams.Send(_outboundBuffer.AsSpan(0, length));
    }
  }

  private void TransmitRecordLocked(DtlsOutboundRecord record)
  {
    var length = RecordLength(record);
    EnsureOutboundCapacity(length);
    _datagrams.Send(_outboundBuffer.AsSpan(0, WriteRecordLocked(_outboundBuffer, record)));
  }

  private int WriteRecordLocked(Span<byte> destination, DtlsOutboundRecord record)
  {
    var sequence = _nextWriteSequence[record.Epoch]++;
    if (record.Epoch == 0)
    {
      return DtlsRecordCodec.Encode(destination, record.Type, 0, sequence, record.Payload.Span);
    }

    var cipher = _writeCiphers[1] ?? throw new InvalidOperationException("A record of epoch 1 was queued before the connection keys existed.");
    var payloadLength = cipher.Protect(((ulong)record.Epoch << 48) | sequence, record.Type, record.Payload.Span, destination[DtlsRecordCodec.HeaderLength..]);
    DtlsRecordCodec.WriteHeader(destination, record.Type, record.Epoch, sequence, payloadLength);
    return DtlsRecordCodec.HeaderLength + payloadLength;
  }
}
