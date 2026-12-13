using System.Net.Http.Json;
using ControlR.ApiClient.Interfaces.V1;
using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.AuditLogs;

namespace ControlR.ApiClient;

internal partial class V1Api
{
  private static string BuildAuditLogsQuery(
    Guid? tenantId,
    int page,
    int pageSize,
    string? actionType,
    string? actorType,
    string? targetType,
    Guid? targetId,
    string? searchText,
    DateTimeOffset? from,
    DateTimeOffset? to)
  {
    var parameters = new List<string>
    {
      $"page={Uri.EscapeDataString(page.ToString())}",
      $"pageSize={Uri.EscapeDataString(pageSize.ToString())}"
    };

    if (tenantId.HasValue)
    {
      parameters.Insert(0, $"tenantId={Uri.EscapeDataString(tenantId.Value.ToString())}");
    }

    if (!string.IsNullOrWhiteSpace(actionType))
    {
      parameters.Add($"actionType={Uri.EscapeDataString(actionType)}");
    }

    if (!string.IsNullOrWhiteSpace(actorType))
    {
      parameters.Add($"actorType={Uri.EscapeDataString(actorType)}");
    }

    if (!string.IsNullOrWhiteSpace(targetType))
    {
      parameters.Add($"targetType={Uri.EscapeDataString(targetType)}");
    }

    if (targetId.HasValue)
    {
      parameters.Add($"targetId={Uri.EscapeDataString(targetId.Value.ToString())}");
    }

    if (!string.IsNullOrWhiteSpace(searchText))
    {
      parameters.Add($"searchText={Uri.EscapeDataString(searchText)}");
    }

    if (from.HasValue)
    {
      parameters.Add($"from={Uri.EscapeDataString(from.Value.ToString("O"))}");
    }

    if (to.HasValue)
    {
      parameters.Add($"to={Uri.EscapeDataString(to.Value.ToString("O"))}");
    }

    return $"?{string.Join("&", parameters)}";
  }

  async Task<ApiResult<AuditLogDetailDto>> IAuditLogsApi.GetAuditLogDetail(
    Guid auditLogId,
    CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      return await _client.HttpClient.GetFromJsonAsync<AuditLogDetailDto>(
        $"{HttpConstants.V1.AuditLogsEndpoint}/{auditLogId}", cancellationToken)
        ?? throw new InvalidOperationException("Empty response from audit log detail endpoint.");
    });
  }

  async Task<ApiResult<AuditLogsResponseDto>> IAuditLogsApi.GetAuditLogs(
    Guid tenantId,
    int page,
    int pageSize,
    string? actionType,
    string? actorType,
    string? targetType,
    Guid? targetId,
    string? searchText,
    DateTimeOffset? from,
    DateTimeOffset? to,
    CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      var query = BuildAuditLogsQuery(
        tenantId, page, pageSize, actionType, actorType, targetType, targetId, searchText, from, to);

      return await _client.HttpClient.GetFromJsonAsync<AuditLogsResponseDto>(
        $"{HttpConstants.V1.AuditLogsEndpoint}{query}", cancellationToken)
        ?? throw new InvalidOperationException("Empty response from audit logs endpoint.");
    });
  }

  async Task<ApiResult<AuditLogsResponseDto>> IAuditLogsApi.GetServerAuditLogs(
    int page,
    int pageSize,
    string? actionType,
    string? actorType,
    string? targetType,
    string? searchText,
    DateTimeOffset? from,
    DateTimeOffset? to,
    CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      var query = BuildAuditLogsQuery(
        null, page, pageSize, actionType, actorType, targetType, null, searchText, from, to);

      return await _client.HttpClient.GetFromJsonAsync<AuditLogsResponseDto>(
        $"{HttpConstants.V1.AuditLogsEndpoint}/server{query}", cancellationToken)
        ?? throw new InvalidOperationException("Empty response from server audit logs endpoint.");
    });
  }
}