using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.AuditLogs;

namespace ControlR.ApiClient.Interfaces.V1;

public interface IAuditLogsApi
{
  [ApiRoute($"{HttpConstants.V1.AuditLogsEndpoint}/{{auditLogId}}", "GET")]
  Task<ApiResult<AuditLogDetailDto>> GetAuditLogDetail(
    Guid auditLogId,
    CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.AuditLogsEndpoint}?tenantId={{tenantId}}", "GET")]
  Task<ApiResult<AuditLogsResponseDto>> GetAuditLogs(
    Guid tenantId,
    int page = 0,
    int pageSize = 50,
    string? actionType = null,
    string? actorType = null,
    string? targetType = null,
    Guid? targetId = null,
    string? searchText = null,
    DateTimeOffset? from = null,
    DateTimeOffset? to = null,
    CancellationToken cancellationToken = default);

  // Sub-route of the audit-logs resource, so it composes from the parent
  // endpoint rather than carrying its own HttpConstants entry (an extra *Endpoint constant must
  // map to an IControlrApi sub-client property, which a sub-route cannot).
  [ApiRoute($"{HttpConstants.V1.AuditLogsEndpoint}/server", "GET")]
  Task<ApiResult<AuditLogsResponseDto>> GetServerAuditLogs(
    int page = 0,
    int pageSize = 50,
    string? actionType = null,
    string? actorType = null,
    string? targetType = null,
    string? searchText = null,
    DateTimeOffset? from = null,
    DateTimeOffset? to = null,
    CancellationToken cancellationToken = default);
}
