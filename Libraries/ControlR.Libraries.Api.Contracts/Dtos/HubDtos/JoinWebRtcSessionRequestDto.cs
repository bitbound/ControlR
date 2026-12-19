namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <param name="SessionId">
/// The session both peers agreed on out of band. Creating the id is the calling subsystem's job.
/// The relay claims an id for whoever joins first, so an id that stands for a real pairing must be
/// unguessable, a GUID or stronger.
/// </param>
/// <param name="Token">
/// The token the currently present participant received when it joined. It gates admission, so a
/// guessed session id cannot read another pair's exchange. It does not establish ownership of the
/// id, so it keeps the exchange confidential rather than the id reserved.
/// </param>
[MessagePackObject(keyAsPropertyName: true)]
public record JoinWebRtcSessionRequestDto(string SessionId, string? Token);
