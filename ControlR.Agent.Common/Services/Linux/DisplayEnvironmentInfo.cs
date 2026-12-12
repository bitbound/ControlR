
namespace ControlR.Agent.Common.Services.Linux;

internal class DisplayEnvironmentInfo
{
  public string Display { get; set; } = ":0";
  public string? DisplayManager { get; set; }

  /// <summary>
  /// False when logind could not be queried, so the login-screen determination is unknown.
  /// </summary>
  public bool IsConclusive { get; set; } = true;

  public bool IsLoginScreen { get; set; }
  public bool IsWayland { get; set; }
  public string? WaylandDisplay { get; set; }
  public string? WaylandRuntimeDir { get; set; }
  public string? XAuthPath { get; set; }
}
