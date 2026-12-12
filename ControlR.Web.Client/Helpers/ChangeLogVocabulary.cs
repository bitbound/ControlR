using System.Reflection;

namespace ControlR.Web.Client.Helpers;

/// <summary>
/// Authorization change log filter vocabularies, reflected once from the shared contract
/// constants so new action/target types appear automatically as they are added.
/// </summary>
public static class ChangeLogVocabulary
{
  public static IReadOnlyList<string> ActionTypes { get; } =
    GetConstValues(typeof(AuditLogActions));

  /// <summary>
  /// Actor types that can appear in stored log entries. Not reflected from
  /// <see cref="AuditLogActorTypes"/> because that constants class also
  /// carries claim-value members (e.g. "device") that are never written as an
  /// <c>ActorPrincipalType</c>. Keep in sync with
  /// <c>PrincipalTypeExtensions.ToAuditLogActorType</c>.
  /// </summary>
  public static IReadOnlyList<string> ActorTypes { get; } =
  [
    AuditLogActorTypes.ServiceAccount,
    AuditLogActorTypes.System,
    AuditLogActorTypes.User
  ];

  public static IReadOnlyList<string> TargetTypes { get; } =
    GetConstValues(typeof(AuditLogTargetTypes));

  private static IReadOnlyList<string> GetConstValues(Type type) =>
    type
      .GetFields(BindingFlags.Public | BindingFlags.Static)
      .Where(field => field.IsLiteral && field.FieldType == typeof(string))
      .Select(field => field.GetRawConstantValue() as string)
      .OfType<string>()
      .Order()
      .ToList();
}
