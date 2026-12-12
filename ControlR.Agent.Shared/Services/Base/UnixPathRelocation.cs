
namespace ControlR.Agent.Shared.Services.Base;

/// <summary>
/// The install that predates the publisher becoming a directory in its paths, and the settings directory
/// that belongs to it.
/// </summary>
/// <param name="InstallDirectory">Where that install's executable lives.</param>
/// <param name="SettingsDirectory">Where that install keeps appsettings.json, which holds its signing key.</param>
public sealed record UnixPathRelocation(string InstallDirectory, string SettingsDirectory);
