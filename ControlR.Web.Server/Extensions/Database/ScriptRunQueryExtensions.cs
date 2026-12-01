using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using ControlR.Libraries.Api.Contracts.FilterSort;
using MudBlazor;

namespace ControlR.Web.Server.Extensions.Database;

/// <summary>
/// Sorting and filtering over a schedule's runs. The counters and the run status are derived from the
/// device rows, so each one is written as an aggregate directly in the query. The predicates repeat
/// because a helper method call in a query lambda does not translate.
/// </summary>
public static class ScriptRunQueryExtensions
{
  public static IQueryable<ScriptRun> ApplySorting(
    this IQueryable<ScriptRun> query,
    IReadOnlyList<ColumnSort>? sortDefinitions)
  {
    if (sortDefinitions is not { Count: > 0 })
    {
      return query.OrderByDescending(x => x.StartedAt);
    }

    IOrderedQueryable<ScriptRun>? orderedQuery = null;

    foreach (var sortDef in sortDefinitions.OrderBy(s => s.SortOrder))
    {
      if (string.IsNullOrWhiteSpace(sortDef.PropertyName))
      {
        continue;
      }

      orderedQuery = sortDef.PropertyName switch
      {
        nameof(ScriptRun.StartedAt) =>
          query.ThenSort(orderedQuery, x => x.StartedAt, sortDef.Descending),
        nameof(ScriptRunDto.FinishedAt) =>
          query.ThenSort(orderedQuery, x => x.Results.Max(r => r.FinishedAt), sortDef.Descending),
        nameof(ScriptRunDto.TotalTargets) =>
          query.ThenSort(orderedQuery, x => x.Results.Count, sortDef.Descending),
        nameof(ScriptRunDto.SucceededCount) =>
          query.ThenSort(
            orderedQuery,
            x => x.Results.Count(r => r.Status == ScriptRunResultStatus.Succeeded),
            sortDef.Descending),
        nameof(ScriptRunDto.FailedCount) =>
          query.ThenSort(
            orderedQuery,
            x => x.Results.Count(r =>
              r.Status == ScriptRunResultStatus.Failed || r.Status == ScriptRunResultStatus.TimedOut),
            sortDef.Descending),
        nameof(ScriptRunDto.SkippedCount) =>
          query.ThenSort(
            orderedQuery,
            x => x.Results.Count(r =>
              r.Status == ScriptRunResultStatus.DeviceOffline ||
              r.Status == ScriptRunResultStatus.DeviceNotFound ||
              r.Status == ScriptRunResultStatus.Unauthorized ||
              r.Status == ScriptRunResultStatus.Expired ||
              r.Status == ScriptRunResultStatus.StillRunning ||
              r.Status == ScriptRunResultStatus.NotDelivered),
            sortDef.Descending),
        nameof(ScriptRunStatus) =>
          query.ThenSort(
            orderedQuery,
            x =>
              x.Results.Any(r =>
                r.Status == ScriptRunResultStatus.Pending || r.Status == ScriptRunResultStatus.Dispatched) ? 0 :
              x.Results.Count == 0 || x.Results.Count(r => r.Status == ScriptRunResultStatus.Succeeded) == 0 ? 1 :
              x.Results.Any(r =>
                r.Status == ScriptRunResultStatus.Failed ||
                r.Status == ScriptRunResultStatus.TimedOut ||
                r.Status == ScriptRunResultStatus.DeviceOffline ||
                r.Status == ScriptRunResultStatus.DeviceNotFound ||
                r.Status == ScriptRunResultStatus.Unauthorized ||
                r.Status == ScriptRunResultStatus.Expired ||
                r.Status == ScriptRunResultStatus.StillRunning ||
                r.Status == ScriptRunResultStatus.NotDelivered) ? 2 :
              3,
            sortDef.Descending),
        _ => orderedQuery
      };
    }

    return orderedQuery ?? query.OrderByDescending(x => x.StartedAt);
  }

  public static IQueryable<ScriptRun> FilterByColumnFilters(
    this IQueryable<ScriptRun> query,
    IReadOnlyList<ColumnFilter>? filterDefinitions,
    ILogger logger)
  {
    if (filterDefinitions is not { Count: > 0 })
    {
      return query;
    }

    foreach (var filter in filterDefinitions)
    {
      if (!filter.Validate())
      {
        logger.LogError("Invalid column filter definition: {@Filter}", filter);
        continue;
      }

      switch (filter.PropertyName)
      {
        case nameof(ScriptRun.StartedAt):
          query = query.FilterByDateColumn(filter.Operator, filter.Value, x => x.StartedAt, logger);
          break;
        case nameof(ScriptRunDto.FinishedAt):
          query = query.FilterByDateColumn(
            filter.Operator,
            filter.Value,
            x => x.Results.Max(r => r.FinishedAt),
            logger);
          break;
        case nameof(ScriptRunDto.TotalTargets):
          query = query.FilterByNumberColumn(filter.Operator, filter.Value, x => x.Results.Count, logger);
          break;
        case nameof(ScriptRunDto.SucceededCount):
          query = query.FilterByNumberColumn(
            filter.Operator,
            filter.Value,
            x => x.Results.Count(r => r.Status == ScriptRunResultStatus.Succeeded),
            logger);
          break;
        case nameof(ScriptRunDto.FailedCount):
          query = query.FilterByNumberColumn(
            filter.Operator,
            filter.Value,
            x => x.Results.Count(r =>
              r.Status == ScriptRunResultStatus.Failed || r.Status == ScriptRunResultStatus.TimedOut),
            logger);
          break;
        case nameof(ScriptRunDto.SkippedCount):
          query = query.FilterByNumberColumn(
            filter.Operator,
            filter.Value,
            x => x.Results.Count(r =>
              r.Status == ScriptRunResultStatus.DeviceOffline ||
              r.Status == ScriptRunResultStatus.DeviceNotFound ||
              r.Status == ScriptRunResultStatus.Unauthorized ||
              r.Status == ScriptRunResultStatus.Expired ||
              r.Status == ScriptRunResultStatus.StillRunning ||
              r.Status == ScriptRunResultStatus.NotDelivered),
            logger);
          break;
        case nameof(ScriptRunStatus):
          query = FilterByStatus(query, filter, logger);
          break;
        default:
          logger.LogError("Unhandled filter property: {PropertyName}", filter.PropertyName);
          break;
      }
    }

    return query;
  }

  // The four outcomes are mutually exclusive, so a status filter becomes plain predicates rather than a
  // comparison against a computed value.
  private static IQueryable<ScriptRun> FilterByStatus(
    IQueryable<ScriptRun> query,
    ColumnFilter filter,
    ILogger logger)
  {
    if (!Enum.TryParse<ScriptRunStatus>(filter.Value, out var status) || !Enum.IsDefined(status))
    {
      logger.LogError("Invalid run status filter value: {FilterValue}", filter.Value);
      return query;
    }

    if (filter.Operator is not (FilterOperator.Enum.Is or FilterOperator.Enum.IsNot))
    {
      logger.LogError("Unsupported run status filter operator: {FilterOperator}", filter.Operator);
      return query;
    }

    IQueryable<ScriptRun> matched = status switch
    {
      ScriptRunStatus.InProgress => query.Where(x =>
        x.Results.Any(r =>
          r.Status == ScriptRunResultStatus.Pending || r.Status == ScriptRunResultStatus.Dispatched)),
      ScriptRunStatus.Failed => query.Where(x =>
        !x.Results.Any(r =>
          r.Status == ScriptRunResultStatus.Pending || r.Status == ScriptRunResultStatus.Dispatched) &&
        (!x.Results.Any() || !x.Results.Any(r => r.Status == ScriptRunResultStatus.Succeeded))),
      ScriptRunStatus.PartiallyCompleted => query.Where(x =>
        !x.Results.Any(r =>
          r.Status == ScriptRunResultStatus.Pending || r.Status == ScriptRunResultStatus.Dispatched) &&
        x.Results.Any(r => r.Status == ScriptRunResultStatus.Succeeded) &&
        x.Results.Any(r =>
          r.Status == ScriptRunResultStatus.Failed ||
          r.Status == ScriptRunResultStatus.TimedOut ||
          r.Status == ScriptRunResultStatus.DeviceOffline ||
          r.Status == ScriptRunResultStatus.DeviceNotFound ||
          r.Status == ScriptRunResultStatus.Unauthorized ||
          r.Status == ScriptRunResultStatus.Expired ||
          r.Status == ScriptRunResultStatus.StillRunning ||
          r.Status == ScriptRunResultStatus.NotDelivered)),
      _ => query.Where(x =>
        !x.Results.Any(r =>
          r.Status == ScriptRunResultStatus.Pending || r.Status == ScriptRunResultStatus.Dispatched) &&
        x.Results.Any(r => r.Status == ScriptRunResultStatus.Succeeded) &&
        !x.Results.Any(r =>
          r.Status == ScriptRunResultStatus.Failed ||
          r.Status == ScriptRunResultStatus.TimedOut ||
          r.Status == ScriptRunResultStatus.DeviceOffline ||
          r.Status == ScriptRunResultStatus.DeviceNotFound ||
          r.Status == ScriptRunResultStatus.Unauthorized ||
          r.Status == ScriptRunResultStatus.Expired ||
          r.Status == ScriptRunResultStatus.StillRunning ||
          r.Status == ScriptRunResultStatus.NotDelivered)),
    };

    if (filter.Operator is FilterOperator.Enum.Is)
    {
      return matched;
    }

    var includedIds = matched.Select(x => x.Id);
    return query.Where(x => !includedIds.Contains(x.Id));
  }
}
