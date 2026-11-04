using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DevicePwsh;

namespace ControlR.ApiClient.Interfaces.V1;

/// <summary>
/// Runs one PowerShell command on a connected device and returns what it produced, as the versioned
/// API publishes it.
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
