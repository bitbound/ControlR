using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;

namespace ControlR.WebRtc.Stun;

// Drives Binding client transactions per RFC 8489 section 6.2: reliable delivery over UDP
// through exponential retransmission, completion on the response whose transaction id matches,
// and abandonment with a null result once the retransmission budget is spent. The send callback
// is supplied per request because one transport sends gathering requests to a STUN server and
// connectivity checks to candidate addresses.
public sealed class StunClient
{
  // RFC 8489 section 6.2.1: RTO of 500 ms and Rc of 7 retransmissions recommended for clients.
  private const int DefaultMaxRetransmissions = 7;

  private static readonly TimeSpan _defaultInitialRetransmissionTimeout = TimeSpan.FromMilliseconds(500);

  private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
  private readonly TimeSpan _initialRetransmissionTimeout;
  private readonly int _maxRetransmissions;
  private readonly ConcurrentDictionary<string, PendingTransaction> _pending = [];

  public StunClient()
      : this(Task.Delay, _defaultInitialRetransmissionTimeout, DefaultMaxRetransmissions)
  {
  }

  // The delay and timing seams exist so tests witness the retransmission schedule without
  // waiting on real time.
  public StunClient(
      Func<TimeSpan, CancellationToken, Task> delayAsync,
      TimeSpan initialRetransmissionTimeout,
      int maxRetransmissions)
  {
    ArgumentNullException.ThrowIfNull(delayAsync);
    if (initialRetransmissionTimeout <= TimeSpan.Zero)
    {
      throw new ArgumentOutOfRangeException(nameof(initialRetransmissionTimeout), "The retransmission timeout must be positive. RFC 8489 section 7.2.1 requires at least 500 ms in practice.");
    }

    if (maxRetransmissions < 0)
    {
      throw new ArgumentOutOfRangeException(nameof(maxRetransmissions), "The retransmission count cannot be negative.");
    }

    _delayAsync = delayAsync;
    _initialRetransmissionTimeout = initialRetransmissionTimeout;
    _maxRetransmissions = maxRetransmissions;
  }

  // Sends the request and completes when its response arrives, the retransmission budget is
  // spent (null), or the token cancels. A request with a password is authenticated, and its
  // response must then carry a valid MESSAGE-INTEGRITY or MESSAGE-INTEGRITY-SHA256 attribute.
  // When expectedRemoteEndPoint is given, only a datagram from that address completes the
  // transaction, which is the connectivity-check symmetry of RFC 8445 section 7.2.5.2.1.
  public async Task<StunMessage?> RequestAsync(
      StunMessage request,
      string? password,
      Func<byte[], CancellationToken, Task> sendAsync,
      CancellationToken cancellationToken,
      IPEndPoint? expectedRemoteEndPoint = null)
  {
    ArgumentNullException.ThrowIfNull(request);
    ArgumentNullException.ThrowIfNull(sendAsync);
    if (!request.IsRequest)
    {
      throw new ArgumentException("Only requests start a client transaction. RFC 8489 section 6.2.", nameof(request));
    }

    var key = ToKey(request.TransactionId.Span);
    var datagram = password is null
        ? request.Write()
        : request.WriteSigned(password, StunIntegrityAlgorithm.Sha1);
    var pending = new PendingTransaction(
        key,
        password,
        expectedRemoteEndPoint,
        new TaskCompletionSource<StunMessage?>(TaskCreationOptions.RunContinuationsAsynchronously));
    if (!_pending.TryAdd(key, pending))
    {
      throw new ArgumentException($"A transaction with id {key} is already in flight.", nameof(request));
    }

    _ = RetransmitAsync(pending, datagram, sendAsync, cancellationToken);
    return await pending.Completion.Task.ConfigureAwait(false);
  }

  // Feeds a received datagram in. Returns true when it completed a client transaction, so the
  // owner knows the message was consumed and does not route it to its request handlers. A
  // transaction with an expected remote endpoint only completes on a datagram from that address.
  public bool TryHandleResponse(ReadOnlySpan<byte> data, IPEndPoint? remoteEndPoint = null)
  {
    // The transaction id is read straight from the fixed header so the pending transaction can
    // supply its password before the full parse; a probe parse without the password would reject
    // an authenticated response before the lookup could happen.
    if (data.Length < StunMessage.HeaderLength
        || (data[0] & 0xC0) != 0
        || BinaryPrimitives.ReadUInt32BigEndian(data[4..8]) != StunMessage.MagicCookie)
    {
      return false;
    }

    var key = ToKey(data[8..20]);
    if (!_pending.TryGetValue(key, out var pending))
    {
      return false;
    }

    if (pending.ExpectedRemoteEndPoint is not null && !pending.ExpectedRemoteEndPoint.Equals(remoteEndPoint))
    {
      return false;
    }

    // An unauthenticated transaction ignores responses carrying integrity, and an authenticated
    // one demands it. RFC 8489 sections 7 and 9.1.3.
    if (!StunMessage.TryParse(data, pending.Password, pending.Password is not null, out var response, out _))
    {
      return false;
    }

    if (response.IsRequest || response.IsIndication)
    {
      return false;
    }

    if (_pending.TryRemove(key, out _) && pending.Completion.TrySetResult(response))
    {
      return true;
    }

    return false;
  }

  private static string ToKey(ReadOnlySpan<byte> transactionId)
  {
    return Convert.ToHexStringLower(transactionId);
  }

  private async Task RetransmitAsync(PendingTransaction pending, byte[] datagram, Func<byte[], CancellationToken, Task> sendAsync, CancellationToken cancellationToken)
  {
    try
    {
      var timeout = _initialRetransmissionTimeout;
      for (var attempt = 0; attempt <= _maxRetransmissions; attempt++)
      {
        if (attempt > 0)
        {
          await _delayAsync(timeout, cancellationToken).ConfigureAwait(false);
          if (pending.Completion.Task.IsCompleted)
          {
            return;
          }

          timeout *= 2;
        }

        await sendAsync(datagram, cancellationToken).ConfigureAwait(false);
      }

      _pending.TryRemove(pending.Key, out _);
      pending.Completion.TrySetResult(null);
    }
    catch (OperationCanceledException)
    {
      _pending.TryRemove(pending.Key, out _);
      pending.Completion.TrySetCanceled(cancellationToken);
    }
    catch (Exception exception)
    {
      _pending.TryRemove(pending.Key, out _);
      pending.Completion.TrySetException(exception);
    }
  }

  private sealed record PendingTransaction(
      string Key,
      string? Password,
      IPEndPoint? ExpectedRemoteEndPoint,
      TaskCompletionSource<StunMessage?> Completion);
}
