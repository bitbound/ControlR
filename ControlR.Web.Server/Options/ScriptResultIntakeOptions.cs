namespace ControlR.Web.Server.Options;

/// <summary>
/// Bounds on the endpoint that accepts finished script results from devices.
/// </summary>
public class ScriptResultIntakeOptions
{

  /// <summary>
  /// One mebibyte. A result carries output the agent already truncated, so the intake body stays far
  /// below the server-wide limit.
  /// </summary>
  public const long DefaultMaxRequestBodyBytes = 1_048_576;

  /// <summary>
  /// The configuration section key for <see cref="ScriptResultIntakeOptions"/> in appsettings.json.
  /// </summary>
  public const string SectionKey = "ScriptResultIntake";

  /// <summary>
  /// Largest accepted request body for one uploaded script result. A value that is not positive falls
  /// back to <see cref="DefaultMaxRequestBodyBytes"/>.
  /// </summary>
  public long MaxRequestBodyBytes { get; set; } = DefaultMaxRequestBodyBytes;
}
