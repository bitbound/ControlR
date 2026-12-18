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
  // RFC 8489 section 6.2.1: Rc of 7 total requests and Rm of 16 RTO of silence after the last
  // request before the transaction is considered failed.
  private const int DefaultFailureTimeoutFactor = 16;
  private const int DefaultRequestCount = 7;

  private static readonly TimeSpan _defaultInitialRetransmissionTimeout = TimeSpan.FromMilliseconds(500);

  private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
  private readonly int _failureTimeoutFactor;
  private readonly TimeSpan _initialRetransmissionTimeout;
  private readonly ConcurrentDictionary<string, PendingTransaction> _pending = [];
  private readonly int _requestCount;

  public StunClient()
      : this(Task.Delay, _defaultInitialRetransmissionTimeout, DefaultRequestCount, DefaultFailureTimeoutFactor)
  {
  }

  // The delay and timing seams exist so tests witness the retransmission schedule without
  // waiting on real time.
  public StunClient(
      Func<TimeSpan, CancellationToken, Task> delayAsync,
      TimeSpan initialRetransmissionTimeout,
      int requestCount,
      int failureTimeoutFactor = DefaultFailureTimeoutFactor)
  {
    ArgumentNullException.ThrowIfNull(delayAsync);
    if (initialRetransmissionTimeout <= TimeSpan.Zero)
    {
      throw new ArgumentOutOfRangeException(nameof(initialRetransmissionTimeout), "The retransmission timeout must be positive. RFC 8489 section 6.2.1 says the initial RTO SHOULD be at least 500 ms over UDP.");
    }

    if (requestCount < 1)
    {
      throw new ArgumentOutOfRangeException(nameof(requestCount), "The request count must be positive. Rc counts the initial request too.");
    }

    if (failureTimeoutFactor < 0)
    {
      throw new ArgumentOutOfRangeException(nameof(failureTimeoutFactor), "The failure timeout factor cannot be negative.");
    }

    _delayAsync = delayAsync;
    _initialRetransmissionTimeout = initialRetransmissionTimeout;
    _requestCount = requestCount;
    _failureTimeoutFactor = failureTimeoutFactor;
  }

  // RFC 8445 section 7.3.1.4: a triggered check cancels the in-progress transaction of the same
  // pair. Retransmission stops, a late response is dropped, and the awaiting RequestAsync throws
  // instead of reporting the null result a timeout produces.
  public void CancelTransaction(ReadOnlySpan<byte> transactionId)
  {
    if (_pending.Remove(ToKey(transactionId), out var pending))
    {
      pending.Cancelled.TrySetResult(true);
    }
  }

  // Completes with the response, with null once the retransmission budget is spent, or throws
  // on cancellation. A credentialed request needs a response with a matching integrity attribute,
  // and only a datagram from expectedRemoteEndPoint completes the transaction, the check
  // symmetry of RFC 8445 section 7.2.5.2.1.
  public Task<StunMessage?> RequestAsync(
      StunMessage request,
      string? password,
      Func<byte[], CancellationToken, Task> sendAsync,
      CancellationToken cancellationToken,
      IPEndPoint? expectedRemoteEndPoint = null)
  {
    return RequestAsync(request, password is null ? null : StunCredential.ShortTerm(password), sendAsync, cancellationToken, expectedRemoteEndPoint);
  }

  public async Task<StunMessage?> RequestAsync(
      StunMessage request,
      StunCredential? credential,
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
    var datagram = credential is null
        ? request.Write()
        : request.WriteSigned(credential, StunIntegrityAlgorithm.Sha1AndSha256);
    var pending = new PendingTransaction(
        key,
        credential,
        expectedRemoteEndPoint,
        new TaskCompletionSource<StunMessage?>(TaskCreationOptions.RunContinuationsAsynchronously));
    if (!_pending.TryAdd(key, pending))
    {
      throw new ArgumentException($"A transaction with id {key} is already in flight.", nameof(request));
    }

    _ = RetransmitAsync(pending, datagram, sendAsync, cancellationToken);
    var completed = await Task.WhenAny(pending.Completion.Task, pending.Cancelled.Task).ConfigureAwait(false);
    if (completed == pending.Completion.Task)
    {
      return await pending.Completion.Task.ConfigureAwait(false);
    }

    throw new OperationCanceledException("The owner cancelled the transaction. RFC 8445 section 7.3.1.4.");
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
    if (!StunMessage.TryParse(data, pending.Credential, pending.Credential is not null, out var response, out _))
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
      for (var attempt = 1; attempt <= _requestCount; attempt++)
      {
        if (attempt > 1)
        {
          await _delayAsync(timeout, cancellationToken).ConfigureAwait(false);
          if (pending.Completion.Task.IsCompleted || pending.Cancelled.Task.IsCompleted)
          {
            return;
          }

          timeout *= 2;
        }

        await sendAsync(datagram, cancellationToken).ConfigureAwait(false);
      }

      // Section 6.2.1: after the last request the client waits Rm times the RTO so a late
      // response to that final request still wins the race against failure.
      await _delayAsync(_failureTimeoutFactor * _initialRetransmissionTimeout, cancellationToken).ConfigureAwait(false);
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
      StunCredential? Credential,
      IPEndPoint? ExpectedRemoteEndPoint,
      TaskCompletionSource<StunMessage?> Completion)
  {
    public TaskCompletionSource<bool> Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
  }
}
