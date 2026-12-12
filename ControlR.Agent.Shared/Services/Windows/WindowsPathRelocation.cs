
namespace ControlR.Agent.Shared.Services.Windows;

/// <summary>
/// The install that lives at the path this brand used before the directory it is being moved out of, and
/// the settings directory that belongs to it.
/// </summary>
/// <param name="InstallDirectory">Where that install's executable is registered to run from.</param>
/// <param name="SettingsDirectory">Where that install keeps appsettings.json, which holds its signing key.</param>
public sealed record WindowsPathRelocation(string InstallDirectory, string SettingsDirectory);
