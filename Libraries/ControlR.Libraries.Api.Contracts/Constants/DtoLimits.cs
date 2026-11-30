namespace ControlR.Libraries.Api.Contracts.Constants;

public static class DtoLimits
{
  public const int AllowedDesktopSessionIdsMaxCount = 32;
  public const int AuthorizationChangeLogMaxPageSize = 200;
  public const int AuthorizationChangeLogSearchTextMaxLength = 128;
  public const int DeviceIdsMaxCount = 1_000;
  public const int ExpirationMinutesDefault = 15;
  public const int ExpirationMinutesMax = 1440;
  public const int ExpirationMinutesMin = 1;
  public const int PermissionAssignmentIdsMaxCount = 1_000;
  public const int PermissionsMaxLength = 100;

  /// <summary>
  /// Ceiling on a single device PowerShell command sent through the direct run endpoint. A stored script
  /// carries its own author-set timeout instead, so this bound does not reach the script library.
  /// </summary>
  public const int PwshCommandTimeoutSecondsMax = 300;
  public const int PwshCommandTimeoutSecondsMin = 1;

  /// <summary>
  /// Ceiling on the script body. A Monaco buffer is free to type megabytes, so the server refuses
  /// those before they reach Postgres rather than relying on a column width.
  /// </summary>
  public const int ScriptContentMaxLength = 256 * 1024;
  public const int ScriptDescriptionMaxLength = 1_000;
  public const int ScriptFolderNameMaxLength = 100;
  public const int ScriptNameMaxLength = 200;

  /// <summary>
  /// Ceiling on one captured output stream of a script result. The agent stops capturing at it and the
  /// column storing it is the same width, so a stored result is never a truncated surprise.
  /// </summary>
  public const int ScriptResultOutputMaxLength = 1024 * 1024;

  public const int ScriptScheduleNameMaxLength = 200;

  /// <summary>
  /// Room for an IANA zone id such as America/Argentina/ComodRivadavia, which is the longest shape the
  /// browser reports. The id is resolved against the host's zone data, not parsed here.
  /// </summary>
  public const int ScriptScheduleTimeZoneIdMaxLength = 64;

  /// <summary>
  /// Ceiling on the timeout a script author may set, one day. Seconds rather than a
  /// <see cref="TimeSpan"/> because the
  /// <see cref="System.ComponentModel.DataAnnotations.RangeAttribute"/> bounds need compile-time constants.
  /// </summary>
  public const int ScriptTimeoutSecondsMax = 86_400;
  public const int ScriptTimeoutSecondsMin = 1;
  public const int ServiceAccountDescriptionMaxLength = 500;
  public const int ServiceAccountNameMaxLength = 100;
  public const int ServiceAccountNameMinLength = 1;
  public const int SessionCorrelationIdMaxLength = 128;
  public const int SessionExpirationMinutesDefault = 480;
  public const int SessionExpirationMinutesMax = 1_440;
  public const int SessionExpirationMinutesMin = 5;
  public const int TenantNameMaxLength = 100;
  public const int UserCorrelationIdMaxLength = 252;
  public const int UserDisplayNameMaxLength = 50;
}
