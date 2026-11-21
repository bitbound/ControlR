using System.Reflection;

namespace ControlR.Web.Server.Options;

/// <summary>
/// Gates for features that are still incomplete. Each flag defaults to off, which hides the
/// feature's navigation, pages, and assignable permissions. Enabling a flag is an explicit opt-in
/// to a feature that may not work yet. It is not a supported production configuration.
/// </summary>
/// <remarks>
/// Kept separate from <see cref="AppOptions"/> so an experimental gate is never mistaken for a
/// support toggle. Flags are temporary. When a feature ships, delete its flag and every gate that
/// reads it so the feature becomes permission-gated like the rest of the product.
/// </remarks>
public class ExperimentalFeatures
{
  /// <summary>
  /// Section name in appsettings.json.
  /// </summary>
  public const string SectionKey = "ExperimentalFeatures";

  /// <summary>
  /// Shows the Flash Assist feature. Incomplete and off by default.
  /// </summary>
  public bool EnableFlashAssist { get; init; }

  /// <summary>
  /// Shows the scripting feature (script library, schedules, and script execution permissions).
  /// Incomplete and off by default.
  /// </summary>
  public bool EnableScripting { get; init; }

  /// <summary>
  /// True when any feature flag is enabled. Reflects over the bool flag properties so adding or
  /// removing a flag requires no change here or at the call sites.
  /// </summary>
  public bool AnyEnabled() =>
    GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
      .Where(property => property.PropertyType == typeof(bool))
      .Any(property => (bool)(property.GetValue(this)
        ?? throw new InvalidOperationException($"Experimental feature flag '{property.Name}' has no value.")));
}