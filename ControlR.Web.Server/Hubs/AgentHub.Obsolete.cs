using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Web.Server.Hubs;

// Builds that predate the handshake split, and the load tester, still call UpdateDeviceSigned by name.
// It delegates to AuthenticateAgent so there is one implementation of the trust boundary, and it
// re-verifies every call, which is what a pinned consumer that still signs each beat expects.
public partial class AgentHub
{
  [Obsolete("Use AuthenticateAgent and SendDeviceHeartbeat. (deprecated 2026-11-06, v0.31.x)")]
  public Task<HubResult<InternalDtos.DeviceResponseDto>> UpdateDeviceSigned(
    SignedDto<DeviceUpdateRequestDto> signedDto)
  {
    return AuthenticateAgent(signedDto);
  }
}
