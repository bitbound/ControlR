using ControlR.Libraries.Api.Contracts.FilterSort;

namespace ControlR.Web.Server.Extensions.Database;

/// <summary>
/// Sorting and filtering over a schedule's runs. Only the stored columns are reachable here. The
/// counters and the run status are aggregated from the device rows after paging, because a filter over
/// those aggregates expands into correlated subqueries the provider cannot translate.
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
        nameof(ScriptRun.StartedAt) => query.ThenSort(orderedQuery, x => x.StartedAt, sortDef.Descending),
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
        default:
          logger.LogError("Unhandled filter property: {PropertyName}", filter.PropertyName);
          break;
      }
    }

    return query;
  }
}