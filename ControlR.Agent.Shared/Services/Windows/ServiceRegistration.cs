
namespace ControlR.Agent.Shared.Services.Windows;

/// <summary>
/// Where a service is registered to run from.
/// </summary>
/// <param name="ExecutablePath">The executable the registration names.</param>
/// <param name="RunArguments">Everything the registration passes to that executable.</param>
/// <param name="Directory">The directory holding <paramref name="ExecutablePath"/>.</param>
public sealed record ServiceRegistration(string ExecutablePath, string RunArguments, string Directory);
