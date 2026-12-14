using System.ComponentModel.DataAnnotations;

using ControlR.Libraries.Api.Contracts.Constants;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.AuditLogs;

public class AuditLogSearchQueryDto
{
  public string? ActionType { get; set; }

  public string? ActorType { get; set; }

  public DateTimeOffset? From { get; set; }

  public int Page { get; set; }

  public int PageSize { get; set; } = 50;

  [MaxLength(DtoLimits.AuditLogSearchTextMaxLength)]
  public string? SearchText { get; set; }

  public Guid? TargetId { get; set; }

  public string? TargetType { get; set; }

  public DateTimeOffset? To { get; set; }
}