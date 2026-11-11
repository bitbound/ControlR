using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Libraries.Api.Contracts.Hubs;

/// <summary>
/// Control plane for ad-hoc remote control sessions against unmanaged devices.
/// The assist app side is anonymous and authenticated only by its one-time code.
/// The technician side additionally requires a signed-in user.
/// </summary>
public interface IAssistHub
{
  Task<HubResult> CancelAssistConsent(CancelAssistConsentRequestDto request);
  Task<HubResult<CreateAssistSessionResponseDto>> CreateAssistSession(CreateAssistSessionRequestDto request);
  Task<HubResult> EndAssistSession(EndAssistSessionRequestDto request);
  Task<HubResult<JoinAssistSessionResponseDto>> JoinAssistSession(JoinAssistSessionRequestDto request);

  /// <summary>
  /// Removes one viewer from a session that keeps running. The customer's own "End session" is a
  /// different control, <see cref="EndAssistSession"/>, and is the one that gets everyone out.
  /// </summary>
  Task<HubResult> RemoveAssistViewer(RemoveAssistViewerRequestDto request);
  Task<HubResult> RespondToAssistConsent(RespondToAssistConsentRequestDto request);
}
