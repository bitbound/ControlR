using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using ControlR.Libraries.Api.Contracts.FilterSort;

namespace ControlR.Web.Server.Extensions.Database;

public static class ScriptRunResultQueryExtensions
{
  public static IQueryable<ScriptRunResult> ApplySorting(
    this IQueryable<ScriptRunResult> query,
    IReadOnlyList<ColumnSort>? sortDefinitions)
  {
    if (sortDefinitions is not { Count: > 0 })
    {
      return query.OrderBy(x => x.DeviceName);
    }

    IOrderedQueryable<ScriptRunResult>? orderedQuery = null;

    foreach (var sortDef in sortDefinitions.OrderBy(s => s.SortOrder))
    {
      if (string.IsNullOrWhiteSpace(sortDef.PropertyName))
      {
        continue;
      }

      orderedQuery = sortDef.PropertyName switch
      {
        nameof(ScriptRunResult.DeviceName) => query.ThenSort(orderedQuery, x => x.DeviceName, sortDef.Descending),
        nameof(ScriptRunResultDto.Alias) =>
          query.ThenSort(
            orderedQuery,
            x => x.Device == null ? string.Empty : x.Device.Alias,
            sortDef.Descending),
        nameof(ScriptRunResultDto.CustomerName) =>
          query.ThenSort(
            orderedQuery,
            x => x.Device == null || x.Device.Customer == null ? string.Empty : x.Device.Customer.Name,
            sortDef.Descending),
        nameof(ScriptRunResult.Status) => query.ThenSort(orderedQuery, x => x.Status, sortDef.Descending),
        nameof(ScriptRunResult.ExitCode) => query.ThenSort(orderedQuery, x => x.ExitCode, sortDef.Descending),
        nameof(ScriptRunResult.StartedAt) => query.ThenSort(orderedQuery, x => x.StartedAt, sortDef.Descending),
        nameof(ScriptRunResult.FinishedAt) => query.ThenSort(orderedQuery, x => x.FinishedAt, sortDef.Descending),
        nameof(ScriptRunResult.Reason) => query.ThenSort(orderedQuery, x => x.Reason, sortDef.Descending),
        _ => orderedQuery
      };
    }

    return orderedQuery ?? query.OrderBy(x => x.DeviceName);
  }

  public static IQueryable<ScriptRunResult> FilterByColumnFilters(
    this IQueryable<ScriptRunResult> query,
    IReadOnlyList<ColumnFilter>? filterDefinitions,
    bool isRelationalDatabase,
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
        case nameof(ScriptRunResult.DeviceName):
          query = query.FilterByStringColumn(filter.Operator, filter.Value, x => x.DeviceName, isRelationalDatabase, logger);
          break;
        case nameof(ScriptRunResult.Reason):
          query = query.FilterByStringColumn(filter.Operator, filter.Value, x => x.Reason, isRelationalDatabase, logger);
          break;
        case nameof(ScriptRunResultDto.Alias):
          query = query.FilterByStringColumn(
            filter.Operator,
            filter.Value,
            x => x.Device == null ? string.Empty : x.Device.Alias,
            isRelationalDatabase,
            logger);
          break;
        case nameof(ScriptRunResultDto.CustomerName):
          query = query.FilterByStringColumn(
            filter.Operator,
            filter.Value,
            x => x.Device == null || x.Device.Customer == null ? string.Empty : x.Device.Customer.Name,
            isRelationalDatabase,
            logger);
          break;
        case nameof(ScriptRunResult.Status):
          query = query.FilterByEnumColumn(filter.Operator, filter.Value, x => x.Status, logger);
          break;
        case nameof(ScriptRunResult.ExitCode):
          query = query.FilterByNumberColumn(filter.Operator, filter.Value, x => x.ExitCode, logger);
          break;
        case nameof(ScriptRunResult.StartedAt):
          query = query.FilterByDateColumn(filter.Operator, filter.Value, x => x.StartedAt, logger);
          break;
        case nameof(ScriptRunResult.FinishedAt):
          query = query.FilterByDateColumn(filter.Operator, filter.Value, x => x.FinishedAt, logger);
          break;
        default:
          logger.LogError("Unhandled filter property: {PropertyName}", filter.PropertyName);
          break;
      }
    }

    return query;
  }

  public static IQueryable<ScriptRunResult> FilterBySearchText(
    this IQueryable<ScriptRunResult> query,
    string? searchText,
    bool isRelationalDatabase)
  {
    if (string.IsNullOrWhiteSpace(searchText))
    {
      return query;
    }

    if (isRelationalDatabase)
    {
      var pattern = $"%{searchText.EscapeLikePattern()}%";
      return query.Where(x =>
        EF.Functions.ILike(x.DeviceName ?? "", pattern, PostgresQueryHelper.LikeEscapeCharacter) ||
        EF.Functions.ILike(
          x.Device == null ? "" : x.Device.Alias,
          pattern,
          PostgresQueryHelper.LikeEscapeCharacter) ||
        EF.Functions.ILike(x.Reason ?? "", pattern, PostgresQueryHelper.LikeEscapeCharacter));
    }

    return query.Where(x =>
      (x.DeviceName ?? "").Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
      (x.Device == null ? "" : x.Device.Alias).Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
      (x.Reason ?? "").Contains(searchText, StringComparison.OrdinalIgnoreCase));
  }
}