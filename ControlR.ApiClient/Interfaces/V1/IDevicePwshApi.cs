using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DevicePwsh;

namespace ControlR.ApiClient.Interfaces.V1;

/// <summary>
/// Runs one PowerShell command on a connected device and returns what it produced, as the versioned
/// API publishes it. The command runs to completion on the device, so a command that fails on the
/// device is still a successful call whose failure text is in the response body.
/// </summary>
public interface IDevicePwshApi
{
  [ApiRoute($"{HttpConstants.V1.DevicesEndpoint}/{{deviceId}}/pwsh?tenantId={{tenantId}}", "POST")]
  Task<ApiResult<PwshExecutionResponseDto>> RunDevicePwsh(
    Guid deviceId,
    Guid tenantId,
    PwshExecutionRequestDto request,
    CancellationToken cancellationToken = default);
}
