using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Services.WebRtc;

namespace ControlR.Web.Server.Hubs;

/// <summary>
/// Session-scoped SDP and trickle-ICE relay between exactly two signed-in peers. The relay reads
/// only enough to refuse oversized or misshapen payloads; it never needs to understand a
/// description. Each relay call addresses the caller's one peer, so a third connection that
/// guessed the session id can neither join nor siphon the exchange.
/// </summary>
[Authorize]
public class WebRtcSessionHub(WebRtcSessionRegistry sessionRegistry)
  : HubWithItems<IWebRtcSessionHubClient>, IWebRtcSessionHub
{
  public const int MaxCandidateLength = 512;
  public const int MaxSdpLength = 8_192;
  public const int MaxSessionIdLength = 128;

  private readonly WebRtcSessionRegistry _sessionRegistry = sessionRegistry;

  public Task<HubResult<string>> JoinWebRtcSessionAsync(JoinWebRtcSessionRequestDto request)
  {
    if (IsInvalidSessionId(request.SessionId))
    {
      return Task.FromResult(
        HubResult.Fail<string>("The session id is invalid.", OperationFailureCode.InvalidInput));
    }

    var joined = _sessionRegistry.TryJoin(request.SessionId, Context.ConnectionId, request.Token);
    return Task.FromResult(
      joined.Success
        ? HubResult.Ok(joined.ConnectionToken!)
        : HubResult.Fail<string>(joined.FailureReason!, joined.FailureCode));
  }

  public Task<HubResult> LeaveWebRtcSessionAsync(LeaveWebRtcSessionRequestDto request)
  {
    if (IsInvalidSessionId(request.SessionId))
    {
      return Task.FromResult(
        HubResult.Fail("The session id is invalid.", OperationFailureCode.InvalidInput));
    }

    var left = _sessionRegistry.TryLeave(request.SessionId, Context.ConnectionId);

    // Ok even when the caller was not a participant: the caller's goal is to be out of the
    // session, and it is.
    return left?.PeerConnectionId is null
      ? Task.FromResult(HubResult.Ok())
      : NotifyPeerGoneAsync(left);
  }

  public override async Task OnDisconnectedAsync(Exception? exception)
  {
    foreach (var left in _sessionRegistry.TryLeaveAll(Context.ConnectionId))
    {
      await Clients.Client(left.PeerConnectionId!).PeerGone(new WebRtcPeerGoneDto(left.SessionId));
    }

    await base.OnDisconnectedAsync(exception);
  }

  public async Task<HubResult> SendIceCandidateAsync(WebRtcIceCandidateMessageDto message)
  {
    if (IsInvalidSessionId(message.SessionId))
    {
      return HubResult.Fail("The session id is invalid.", OperationFailureCode.InvalidInput);
    }

    // A null candidate carries end-of-candidates. A blank string is not that.
    if (message.Candidate is not null &&
        (string.IsNullOrWhiteSpace(message.Candidate) || message.Candidate.Length > MaxCandidateLength))
    {
      return HubResult.Fail("The candidate is invalid.", OperationFailureCode.InvalidInput);
    }

    var peerConnectionId = _sessionRegistry.TryGetPeerConnectionId(
      message.SessionId,
      Context.ConnectionId);
    if (peerConnectionId is null)
    {
      return HubResult.Fail(
        "The caller has no peer in that session.",
        OperationFailureCode.NotFound);
    }

    await Clients.Client(peerConnectionId).ReceiveIceCandidate(message);
    return HubResult.Ok();
  }

  public async Task<HubResult> SendSdpAnswerAsync(WebRtcSdpMessageDto message)
  {
    return await SendSdpAsync(
      message,
      "answer",
      (client, payload) => client.ReceiveSdpAnswer(payload));
  }

  public async Task<HubResult> SendSdpOfferAsync(WebRtcSdpMessageDto message)
  {
    return await SendSdpAsync(
      message,
      "offer",
      (client, payload) => client.ReceiveSdpOffer(payload));
  }

  private static bool IsInvalidSessionId(string? sessionId)
  {
    return string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > MaxSessionIdLength;
  }

  private async Task<HubResult> NotifyPeerGoneAsync(WebRtcSessionRegistry.LeaveNote left)
  {
    await Clients.Client(left.PeerConnectionId!).PeerGone(new WebRtcPeerGoneDto(left.SessionId));
    return HubResult.Ok();
  }

  private async Task<HubResult> SendSdpAsync(
    WebRtcSdpMessageDto message,
    string expectedType,
    Func<IWebRtcSessionHubClient, WebRtcSdpMessageDto, Task> deliver)
  {
    if (IsInvalidSessionId(message.SessionId))
    {
      return HubResult.Fail("The session id is invalid.", OperationFailureCode.InvalidInput);
    }

    if (!string.Equals(message.Type, expectedType, StringComparison.OrdinalIgnoreCase))
    {
      return HubResult.Fail(
        $"The description type must be {expectedType}.",
        OperationFailureCode.InvalidInput);
    }

    if (string.IsNullOrEmpty(message.Sdp) || message.Sdp.Length > MaxSdpLength)
    {
      return HubResult.Fail("The description is invalid.", OperationFailureCode.InvalidInput);
    }

    var peerConnectionId = _sessionRegistry.TryGetPeerConnectionId(
      message.SessionId,
      Context.ConnectionId);
    if (peerConnectionId is null)
    {
      return HubResult.Fail(
        "The caller has no peer in that session.",
        OperationFailureCode.NotFound);
    }

    await deliver(Clients.Client(peerConnectionId), message);
    return HubResult.Ok();
  }
}
