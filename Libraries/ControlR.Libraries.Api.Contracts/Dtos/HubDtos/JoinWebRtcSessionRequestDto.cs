namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <param name="SessionId">
/// The session both peers agreed on out of band. Creating the id is the calling subsystem's job.
/// </param>
/// <param name="Token">
/// The token the existing participant received when it joined. Required once a participant is
/// present, so a guessed session id only ever creates the caller's own session.
/// </param>
[MessagePackObject(keyAsPropertyName: true)]
public record JoinWebRtcSessionRequestDto(string SessionId, string? Token);
