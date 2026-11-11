namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
/// Removes one viewer while the session keeps running for everyone else. Distinct from
/// EndAssistSessionRequestDto, which is the customer's everyone-out control.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record RemoveAssistViewerRequestDto(
  Guid SessionId,
  Guid ViewerId);
