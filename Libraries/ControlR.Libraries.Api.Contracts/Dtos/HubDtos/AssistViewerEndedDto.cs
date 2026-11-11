namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
/// One viewer has left a session that keeps running. Distinct from
/// AssistSessionEndedDto, which ends the session for everyone.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record AssistViewerEndedDto(
  Guid SessionId,
  Guid ViewerId,
  AssistSessionEndedReason Reason);
