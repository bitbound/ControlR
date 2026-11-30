using System.Globalization;
using System.Linq.Expressions;
using MudBlazor;

namespace ControlR.Web.Server.Extensions.Database;

/// <summary>
/// Turns a data grid's column filters and sorts into a query for any entity. The caller supplies the
/// property selector, so a definition never reaches a column the caller did not name.
/// </summary>
public static class ColumnQueryExtensions
{
  public static IQueryable<T> FilterByBooleanColumn<T>(
    this IQueryable<T> query,
    string filterOperator,
    string? filterValue,
    Expression<Func<T, bool>> propertySelector,
    ILogger logger)
  {
    if (!bool.TryParse(filterValue, out var boolValue))
    {
      return query;
    }

    switch (filterOperator)
    {
      case FilterOperator.Boolean.Is:
        var parameter = propertySelector.Parameters[0];
        var body = boolValue ? propertySelector.Body : Expression.Not(propertySelector.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(body, parameter));
      default:
        logger.LogError("Unsupported boolean filter operator: {FilterOperator}", filterOperator);
        return query;
    }
  }

  public static IQueryable<T> FilterByDateColumn<T>(
    this IQueryable<T> query,
    string filterOperator,
    string? filterValue,
    Expression<Func<T, DateTimeOffset?>> propertySelector,
    ILogger logger)
  {
    switch (filterOperator)
    {
      case FilterOperator.DateTime.Empty:
        return query.Where(Replace(propertySelector, d => d == null));
      case FilterOperator.DateTime.NotEmpty:
        return query.Where(Replace(propertySelector, d => d != null));
    }

    // The grid sends an ISO 8601 round-trip value, so the offset survives the browser's culture.
    if (!DateTimeOffset.TryParse(filterValue, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value))
    {
      logger.LogError("Invalid date filter value: {FilterValue}", filterValue);
      return query;
    }

    switch (filterOperator)
    {
      case FilterOperator.DateTime.Is:
        return query.Where(Replace(propertySelector, d => d == value));
      case FilterOperator.DateTime.IsNot:
        return query.Where(Replace(propertySelector, d => d != value));
      case FilterOperator.DateTime.After:
        return query.Where(Replace(propertySelector, d => d > value));
      case FilterOperator.DateTime.OnOrAfter:
        return query.Where(Replace(propertySelector, d => d >= value));
      case FilterOperator.DateTime.Before:
        return query.Where(Replace(propertySelector, d => d < value));
      case FilterOperator.DateTime.OnOrBefore:
        return query.Where(Replace(propertySelector, d => d <= value));
      default:
        logger.LogError("Unsupported date filter operator: {FilterOperator}", filterOperator);
        return query;
    }
  }

  public static IQueryable<T> FilterByEnumColumn<T, TEnum>(
    this IQueryable<T> query,
    string filterOperator,
    string? filterValue,
    Expression<Func<T, TEnum>> propertySelector,
    ILogger logger)
    where TEnum : struct, Enum
  {
    if (!Enum.TryParse<TEnum>(filterValue, out var value) || !Enum.IsDefined(value))
    {
      logger.LogError("Invalid enum filter value: {FilterValue}", filterValue);
      return query;
    }

    var parameter = propertySelector.Parameters[0];
    var constant = Expression.Constant(value, typeof(TEnum));

    switch (filterOperator)
    {
      case FilterOperator.Enum.Is:
        return query.Where(Expression.Lambda<Func<T, bool>>(
          Expression.Equal(propertySelector.Body, constant), parameter));
      case FilterOperator.Enum.IsNot:
        return query.Where(Expression.Lambda<Func<T, bool>>(
          Expression.NotEqual(propertySelector.Body, constant), parameter));
      default:
        logger.LogError("Unsupported enum filter operator: {FilterOperator}", filterOperator);
        return query;
    }
  }

  public static IQueryable<T> FilterByNumberColumn<T>(
    this IQueryable<T> query,
    string filterOperator,
    string? filterValue,
    Expression<Func<T, double?>> propertySelector,
    ILogger logger)
  {
    if (!double.TryParse(filterValue, out var numberValue))
    {
      switch (filterOperator)
      {
        case FilterOperator.Number.Empty:
          return query.Where(Replace(propertySelector, d => d == null || d == 0));
        case FilterOperator.Number.NotEmpty:
          return query.Where(Replace(propertySelector, d => d != null && d != 0));
        default:
          logger.LogError("Invalid double filter value: {FilterValue}", filterValue);
          return query;
      }
    }

    switch (filterOperator)
    {
      case FilterOperator.Number.Equal:
        return query.Where(Replace(propertySelector, d => d == numberValue));
      case FilterOperator.Number.NotEqual:
        return query.Where(Replace(propertySelector, d => d != numberValue));
      case FilterOperator.Number.GreaterThan:
        return query.Where(Replace(propertySelector, d => d > numberValue));
      case FilterOperator.Number.GreaterThanOrEqual:
        return query.Where(Replace(propertySelector, d => d >= numberValue));
      case FilterOperator.Number.LessThan:
        return query.Where(Replace(propertySelector, d => d < numberValue));
      case FilterOperator.Number.LessThanOrEqual:
        return query.Where(Replace(propertySelector, d => d <= numberValue));
      default:
        logger.LogError("Unsupported numeric filter operator: {FilterOperator}", filterOperator);
        return query;
    }
  }

  public static IQueryable<T> FilterByStringColumn<T>(
    this IQueryable<T> query,
    string filterOperator,
    string? filterValue,
    Expression<Func<T, string?>> propertySelector,
    bool isRelationalDatabase,
    ILogger logger)
  {
    filterValue ??= string.Empty;

    if (isRelationalDatabase)
    {
      var escapedFilterValue = filterValue.EscapeLikePattern();

      // Contains/NotContains, StartsWith, EndsWith, Equal/NotEqual all reduce to one ILIKE
      // comparison. The operator only decides where the wildcards go and whether the result is
      // negated.
      var pattern = filterOperator switch
      {
        FilterOperator.String.Contains or FilterOperator.String.NotContains => $"%{escapedFilterValue}%",
        FilterOperator.String.EndsWith => $"%{escapedFilterValue}",
        FilterOperator.String.StartsWith => $"{escapedFilterValue}%",
        FilterOperator.String.Equal or FilterOperator.String.NotEqual => escapedFilterValue,
        _ => null
      };

      if (pattern is not null)
      {
        var negated = filterOperator is FilterOperator.String.NotContains or FilterOperator.String.NotEqual;
        return query.Where(Replace(propertySelector, p => negated
          ? !EF.Functions.ILike(p!, pattern, PostgresQueryHelper.LikeEscapeCharacter)
          : EF.Functions.ILike(p!, pattern, PostgresQueryHelper.LikeEscapeCharacter)));
      }

      switch (filterOperator)
      {
        case FilterOperator.String.Empty:
          return query.Where(Replace(propertySelector, p => string.IsNullOrWhiteSpace(p)));
        case FilterOperator.String.NotEmpty:
          return query.Where(Replace(propertySelector, p => !string.IsNullOrWhiteSpace(p)));
        default:
          logger.LogError("Unsupported string filter operator for relational database: {FilterOperator}", filterOperator);
          return query;
      }
    }

    switch (filterOperator)
    {
      case FilterOperator.String.Contains:
        return query.Where(Replace(propertySelector, p => p!.Contains(filterValue, StringComparison.OrdinalIgnoreCase)));
      case FilterOperator.String.Empty:
        return query.Where(Replace(propertySelector, p => string.IsNullOrWhiteSpace(p)));
      case FilterOperator.String.EndsWith:
        return query.Where(Replace(propertySelector, p => p!.EndsWith(filterValue, StringComparison.OrdinalIgnoreCase)));
      case FilterOperator.String.Equal:
        return query.Where(Replace(propertySelector, p => p!.Equals(filterValue, StringComparison.OrdinalIgnoreCase)));
      case FilterOperator.String.NotContains:
        return query.Where(Replace(propertySelector, p => !p!.Contains(filterValue, StringComparison.OrdinalIgnoreCase)));
      case FilterOperator.String.NotEmpty:
        return query.Where(Replace(propertySelector, p => !string.IsNullOrWhiteSpace(p)));
      case FilterOperator.String.NotEqual:
        return query.Where(Replace(propertySelector, p => !p!.Equals(filterValue, StringComparison.OrdinalIgnoreCase)));
      case FilterOperator.String.StartsWith:
        return query.Where(Replace(propertySelector, p => p!.StartsWith(filterValue, StringComparison.OrdinalIgnoreCase)));
      default:
        logger.LogError("Unsupported string filter operator for non-relational database: {FilterOperator}", filterOperator);
        return query;
    }
  }

  public static IOrderedQueryable<T> ThenSort<T, TKey>(
    this IQueryable<T> query,
    IOrderedQueryable<T>? orderedQuery,
    Expression<Func<T, TKey>> keySelector,
    bool descending)
  {
    if (orderedQuery is null)
    {
      return descending ? query.OrderByDescending(keySelector) : query.OrderBy(keySelector);
    }

    return descending ? orderedQuery.ThenByDescending(keySelector) : orderedQuery.ThenBy(keySelector);
  }

  /// <summary>
  /// Rewrites a condition written against the column into one written against the entity, so the
  /// condition stays readable while the query still binds to the entity's parameter.
  /// </summary>
  private static Expression<Func<T, bool>> Replace<T, TColumn>(
    Expression<Func<T, TColumn>> propertySelector,
    Expression<Func<TColumn, bool>> condition)
  {
    var visitor = new ParameterReplacerVisitor(condition.Parameters[0], propertySelector.Body);
    var body = visitor.Visit(condition.Body) ??
      throw new InvalidOperationException("The column condition could not be rewritten.");

    return Expression.Lambda<Func<T, bool>>(body, propertySelector.Parameters[0]);
  }

  private class ParameterReplacerVisitor(ParameterExpression oldParameter, Expression newExpression) : ExpressionVisitor
  {
    private readonly Expression _newExpression = newExpression;
    private readonly ParameterExpression _oldParameter = oldParameter;

    protected override Expression VisitParameter(ParameterExpression node)
    {
      return node == _oldParameter ? _newExpression : base.VisitParameter(node);
    }
  }
}
