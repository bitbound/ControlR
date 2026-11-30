using System.Linq.Expressions;
using ControlR.Libraries.Api.Contracts.FilterSort;
using MudBlazor;

namespace ControlR.Web.Server.Extensions.Database;

public static class DeviceQueryExtensions
{
  public static IQueryable<Device> ApplySorting(
    this IQueryable<Device> query,
    IReadOnlyList<DeviceColumnSort>? sortDefinitions)
  {
    if (sortDefinitions is not { Count: > 0 })
    {
      return query.OrderBy(x => x.CreatedAt);
    }

    IOrderedQueryable<Device>? orderedQuery = null;

    foreach (var sortDef in sortDefinitions.OrderBy(s => s.SortOrder))
    {
      if (string.IsNullOrWhiteSpace(sortDef.PropertyName))
      {
        continue;
      }

      orderedQuery = sortDef.PropertyName switch
      {
        nameof(Device.Name) => query.ThenSort(orderedQuery, d => d.Name, sortDef.Descending),
        nameof(Device.IsOnline) => query.ThenSort(orderedQuery, d => d.IsOnline, sortDef.Descending),
        nameof(Device.CpuUtilization) => query.ThenSort(orderedQuery, d => d.CpuUtilization, sortDef.Descending),
        nameof(Device.UsedMemoryPercent) => query.ThenSort(orderedQuery, d => d.UsedMemory / d.TotalMemory, sortDef.Descending),
        nameof(Device.UsedStoragePercent) => query.ThenSort(orderedQuery, d => d.UsedStorage / d.TotalStorage, sortDef.Descending),
        _ => orderedQuery
      };
    }

    return orderedQuery ?? query.OrderBy(x => x.CreatedAt);
  }

  public static IQueryable<Device> FilterByColumnFilters(
    this IQueryable<Device> query,
    IReadOnlyList<DeviceColumnFilter>? filterDefinitions,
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
        case nameof(Device.Name):
          query = query.FilterByStringColumn(filter.Operator, filter.Value, d => d.Name, isRelationalDatabase, logger);
          break;
        case nameof(Device.Alias):
          query = query.FilterByStringColumn(filter.Operator, filter.Value, d => d.Alias, isRelationalDatabase, logger);
          break;
        case nameof(Device.OsDescription):
          query = query.FilterByStringColumn(filter.Operator, filter.Value, d => d.OsDescription, isRelationalDatabase, logger);
          break;
        case nameof(Device.ConnectionId):
          query = query.FilterByStringColumn(filter.Operator, filter.Value, d => d.ConnectionId, isRelationalDatabase, logger);
          break;
        case nameof(Device.IsOnline):
          query = query.FilterByBooleanColumn(filter.Operator, filter.Value, d => d.IsOnline, logger);
          break;
        case nameof(Device.CpuUtilization):
          query = query.FilterByNumberColumn(filter.Operator, filter.Value, d => d.CpuUtilization, logger);
          break;
        case nameof(Device.UsedMemoryPercent):
          query = query.FilterByNumberColumn(
            filter.Operator,
            filter.Value,
            d => d.UsedMemory / d.TotalMemory,
            logger);
          break;
        case nameof(Device.UsedStoragePercent):
          query = query.FilterByNumberColumn(
            filter.Operator,
            filter.Value,
            d => d.UsedStorage / d.TotalStorage,
            logger);
          break;
        default:
          logger.LogError("Unhandled filter property: {PropertyName}", filter.PropertyName);
          break;
      }
    }
    return query;
  }

  public static IQueryable<Device> FilterByCustomerIds(
    this IQueryable<Device> query,
    IReadOnlyList<Guid>? customerIds)
  {
    if (customerIds is not { Count: > 0 })
    {
      return query;
    }

    return query.Where(d => d.CustomerId.HasValue && customerIds.Contains(d.CustomerId.Value));
  }

  public static IQueryable<Device> FilterByOnlineOffline(
    this IQueryable<Device> query,
    bool hideOfflineDevices)
  {
    if (hideOfflineDevices)
    {
      return query.Where(d => d.IsOnline);
    }
    return query;
  }

  public static IQueryable<Device> FilterBySearchText(
    this IQueryable<Device> query,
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
      return query.Where(d =>
          EF.Functions.ILike(d.Name ?? "", pattern, PostgresQueryHelper.LikeEscapeCharacter) ||
          EF.Functions.ILike(d.Alias ?? "", pattern, PostgresQueryHelper.LikeEscapeCharacter) ||
          EF.Functions.ILike(d.DnsHostName ?? "", pattern, PostgresQueryHelper.LikeEscapeCharacter) ||
          EF.Functions.ILike(d.OsDescription ?? "", pattern, PostgresQueryHelper.LikeEscapeCharacter) ||
          // Maybe add this back when surfaced in the UI.
          //EF.Functions.ILike(d.ConnectionId ?? "", pattern, PostgresQueryHelper.LikeEscapeCharacter) ||
          EF.Functions.ILike(string.Join("", d.CurrentUsers) ?? "", pattern, PostgresQueryHelper.LikeEscapeCharacter));
    }

    return query.Where(d =>
      d.Name.Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
      d.Alias.Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
      d.DnsHostName.Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
      d.OsDescription.Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
      // Maybe add this back when surfaced in the UI.
      //d.ConnectionId.Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
      string.Join("", d.CurrentUsers).Contains(searchText, StringComparison.OrdinalIgnoreCase));
  }

  public static IQueryable<Device> FilterByTagsAndDeviceGroups(
    this IQueryable<Device> query,
    IReadOnlyList<Guid>? tagIds,
    FilterMatchMode tagMode,
    IReadOnlyList<Guid>? deviceGroupIds,
    FilterMatchMode deviceGroupMode,
    bool showOnlyUntaggedDevices,
    bool showOnlyUngroupedDevices = false)
  {
    // "Show only" is exclusive. When active, it disregards any ids in the request.
    // It returns only devices with zero tags and/or zero group memberships.
    if (showOnlyUntaggedDevices)
    {
      query = query.Where(d => !d.Tags!.Any());
    }
    else if (tagIds is { Count: > 0 })
    {
      query = query.Where(BuildTagMatchPredicate(tagIds, tagMode));
    }

    if (showOnlyUngroupedDevices)
    {
      query = query.Where(d => !d.DeviceGroupMembers!.Any());
    }
    else if (deviceGroupIds is { Count: > 0 })
    {
      query = query.Where(BuildDeviceGroupMatchPredicate(deviceGroupIds, deviceGroupMode));
    }

    return query;
  }

  private static Expression<Func<Device, bool>> BuildDeviceGroupMatchPredicate(
    IReadOnlyList<Guid>? deviceGroupIds,
    FilterMatchMode mode)
  {
    if (mode == FilterMatchMode.All)
    {
      return d =>
        d.DeviceGroupMembers!.Any() &&
        deviceGroupIds!.All(id => d.DeviceGroupMembers!.Any(m => m.DeviceGroupId == id));
    }

    return d => d.DeviceGroupMembers!.Any(m => deviceGroupIds!.Contains(m.DeviceGroupId));
  }

  private static Expression<Func<Device, bool>> BuildTagMatchPredicate(
    IReadOnlyList<Guid> tagIds,
    FilterMatchMode mode)
  {
    if (mode == FilterMatchMode.All)
    {
      return d =>
        d.Tags!.Any() &&
        tagIds.All(id => d.Tags!.Any(t => t.Id == id));
    }

    return d => d.Tags!.Any(t => tagIds.Contains(t.Id));
  }
}
