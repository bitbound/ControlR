using System.Net;
using ControlR.WebRtc.Stun;

namespace ControlR.WebRtc.Tests.Stun;

public class StunClientTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CancelTransaction_WhenInFlight_StopsRetransmissionAndCancelsTheAwaitingRequest()
  {
    // RFC 8445 section 7.3.1.4: the cancelled transaction retransmits no further and is not
    // scored as a timeout.
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var (client, sends) = BuildClient(gate.Task);
    var request = BuildRequest();

    var pendingRequest = client.RequestAsync(request, (string?)null, Send(sends), CancellationToken.None);
    Assert.Single(sends);

    client.CancelTransaction(request.TransactionId.Span);
    gate.SetResult();

    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pendingRequest);
    Assert.Single(sends);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData(-1)]
  [InlineData(0)]
  public void Ctor_WhenRequestCountInvalid_ThrowsArgumentOutOfRangeException(int requestCount)
  {
    Assert.Throws<ArgumentOutOfRangeException>(() => new StunClient(static (_, _) => Task.CompletedTask, TimeSpan.FromMilliseconds(500), requestCount));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Ctor_WhenRetransmissionTimeoutNotPositive_ThrowsArgumentOutOfRangeException()
  {
    Assert.Throws<ArgumentOutOfRangeException>(() => new StunClient(static (_, _) => Task.CompletedTask, TimeSpan.Zero, 7));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RequestAsync_WhenAuthenticated_SendsIntegrityAndDemandsItOnTheResponse()
  {
    const string password = "VOkJxbRl1RmTxUk/WvJxBt";
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var (client, sends) = BuildClient(gate.Task);
    var request = BuildRequest();

    var pendingRequest = client.RequestAsync(request, password, Send(sends), CancellationToken.None);

    // RFC 8489 section 9.1.2: a signed request carries both integrity attributes.
    Assert.Equal(request.WriteSigned(password, StunIntegrityAlgorithm.Sha1AndSha256), Assert.Single(sends));

    var unsigned = BuildSuccessResponse(request.TransactionId.ToArray());
    Assert.False(client.TryHandleResponse(unsigned.Write()));

    var signed = BuildSuccessResponse(request.TransactionId.ToArray());
    Assert.True(client.TryHandleResponse(signed.WriteSigned(password, StunIntegrityAlgorithm.Sha1)));

    var result = await pendingRequest;
    Assert.Equal(StunMessageType.BindingSuccessResponse, result!.MessageType);
    gate.SetResult();
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RequestAsync_WhenCancelled_ThrowsOperationCanceled()
  {
    using var cancellation = new CancellationTokenSource();
    var (client, _) = BuildClient(delayOverride: (_, token) => Task.Delay(Timeout.InfiniteTimeSpan, token));
    var request = BuildRequest();

    var pendingRequest = client.RequestAsync(request, (string?)null, Send([]), cancellation.Token);
    cancellation.Cancel();

    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pendingRequest);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RequestAsync_WhenErrorResponseArrives_CompletesWithItUninterpreted()
  {
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var (client, _) = BuildClient(gate.Task);
    var request = BuildRequest();

    var pendingRequest = client.RequestAsync(request, (string?)null, Send([]), CancellationToken.None);
    var error = new StunMessage(StunMessageType.BindingErrorResponse, request.TransactionId, [StunAttribute.ErrorCode(487, "Role Conflict")]);
    Assert.True(client.TryHandleResponse(error.Write()));

    var result = await pendingRequest;
    Assert.True(result!.TryGetErrorCode(out var errorCode));
    Assert.Equal(487, errorCode!.Code);
    gate.SetResult();
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RequestAsync_WhenExpectedRemoteEndPointSetAndSourceUnknown_IgnoresTheResponse()
  {
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var (client, _) = BuildClient(gate.Task);
    var request = BuildRequest();
    var response = BuildSuccessResponse(request.TransactionId.ToArray());

    var pendingRequest = client.RequestAsync(request, (string?)null, Send([]), CancellationToken.None, new IPEndPoint(IPAddress.Parse("203.0.113.9"), 3478));

    Assert.False(client.TryHandleResponse(response.Write()));

    gate.SetResult();
    Assert.Null(await pendingRequest);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RequestAsync_WhenExpectedRemoteEndPointSet_CompletesOnlyForThatSourceAddress()
  {
    // RFC 8445 section 7.2.5.2.1: a response whose source is not the destination of the request
    // is not symmetric and must not complete the check's transaction.
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var (client, _) = BuildClient(gate.Task);
    var request = BuildRequest();
    var response = BuildSuccessResponse(request.TransactionId.ToArray());
    var expected = new IPEndPoint(IPAddress.Parse("203.0.113.9"), 3478);
    var other = new IPEndPoint(IPAddress.Parse("203.0.113.10"), 3478);

    var pendingRequest = client.RequestAsync(request, (string?)null, Send([]), CancellationToken.None, expected);

    Assert.False(client.TryHandleResponse(response.Write(), other));
    Assert.True(client.TryHandleResponse(response.Write(), expected));

    var result = await pendingRequest;
    Assert.Equal(StunMessageType.BindingSuccessResponse, result!.MessageType);
    gate.SetResult();
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RequestAsync_WhenMatchingResponseArrives_CompletesWithIt()
  {
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var (client, sends) = BuildClient(gate.Task);
    var request = BuildRequest();
    var response = BuildSuccessResponse(request.TransactionId.ToArray());

    var pendingRequest = client.RequestAsync(request, (string?)null, Send(sends), CancellationToken.None);
    Assert.True(client.TryHandleResponse(response.Write()));

    var result = await pendingRequest;
    Assert.Equal(StunMessageType.BindingSuccessResponse, result!.MessageType);
    Assert.Single(sends);
    gate.SetResult();
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RequestAsync_WhenNeverAnswered_ReturnsNullAfterRetransmittingWithDoublingBackoff()
  {
    var delays = new List<TimeSpan>();
    var (client, sends) = BuildClient(delayOverride: (timeout, _) =>
    {
      delays.Add(timeout);
      return Task.CompletedTask;
    });

    var result = await client.RequestAsync(BuildRequest(), (string?)null, Send(sends), CancellationToken.None);

    Assert.Null(result);

    // Rc of 7 total requests, then Rm times the RTO of silence after the last one.
    // RFC 8489 section 6.2.1.
    Assert.Equal(7, sends.Count);
    Assert.Equal(7, delays.Count);
    Assert.Equal(TimeSpan.FromMilliseconds(500), delays[0]);
    Assert.Equal(TimeSpan.FromSeconds(16), delays[5]);
    Assert.Equal(TimeSpan.FromSeconds(8), delays[6]);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RequestAsync_WhenNotARequest_ThrowsArgumentException()
  {
    var (client, _) = BuildClient();
    var response = BuildSuccessResponse(StunMessage.GenerateTransactionId());

    await Assert.ThrowsAsync<ArgumentException>(() => client.RequestAsync(response, (string?)null, Send([]), CancellationToken.None));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RequestAsync_WhenSecondRequestReusesTheTransactionId_ThrowsArgumentException()
  {
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var (client, sends) = BuildClient(gate.Task);
    var request = BuildRequest();

    var pendingRequest = client.RequestAsync(request, (string?)null, Send(sends), CancellationToken.None);

    await Assert.ThrowsAsync<ArgumentException>(() => client.RequestAsync(request, (string?)null, Send(sends), CancellationToken.None));

    gate.SetResult();
    Assert.Null(await pendingRequest);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RequestAsync_WhenUnauthenticated_IgnoresResponsesCarryingIntegrity()
  {
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var (client, _) = BuildClient(gate.Task);
    var request = BuildRequest();

    var pendingRequest = client.RequestAsync(request, (string?)null, Send([]), CancellationToken.None);
    var signed = BuildSuccessResponse(request.TransactionId.ToArray());

    Assert.False(client.TryHandleResponse(signed.WriteSigned("other", StunIntegrityAlgorithm.Sha1)));

    gate.SetResult();
    Assert.Null(await pendingRequest);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryHandleResponse_WhenGarbage_ReturnsFalse()
  {
    var (client, _) = BuildClient();

    Assert.False(client.TryHandleResponse("not a stun message at all"u8));
    Assert.False(client.TryHandleResponse([]));
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData(StunMessageType.BindingRequest)]
  [InlineData(StunMessageType.BindingIndication)]
  public void TryHandleResponse_WhenNotAResponse_ReturnsFalse(StunMessageType messageType)
  {
    var (client, _) = BuildClient();
    var message = new StunMessage(messageType, StunMessage.GenerateTransactionId(), []);

    Assert.False(client.TryHandleResponse(message.Write()));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryHandleResponse_WhenTransactionIdUnknown_ReturnsFalse()
  {
    var (client, _) = BuildClient();

    Assert.False(client.TryHandleResponse(BuildSuccessResponse(StunMessage.GenerateTransactionId()).Write()));
  }

  private static (StunClient Client, List<byte[]> Sends) BuildClient(Task? holdUntilDelay = null, Func<TimeSpan, CancellationToken, Task>? delayOverride = null)
  {
    Func<TimeSpan, CancellationToken, Task> delayAsync = delayOverride
        ?? ((_, _) => holdUntilDelay is null ? Task.CompletedTask : holdUntilDelay);
    var client = new StunClient(delayAsync, TimeSpan.FromMilliseconds(500), 7);
    return (client, []);
  }

  private static StunMessage BuildRequest()
  {
    return new StunMessage(StunMessageType.BindingRequest, StunMessage.GenerateTransactionId(), [StunAttribute.Create(StunAttributeType.Software, "client")]);
  }

  private static StunMessage BuildSuccessResponse(byte[] transactionId)
  {
    return new StunMessage(
        StunMessageType.BindingSuccessResponse,
        transactionId,
        [StunAttribute.XorMappedAddress(new IPEndPoint(IPAddress.Parse("203.0.113.9"), 40000), transactionId)]);
  }

  private static Func<byte[], CancellationToken, Task> Send(List<byte[]> sends)
  {
    return (datagram, _) =>
    {
      sends.Add(datagram);
      return Task.CompletedTask;
    };
  }
}
