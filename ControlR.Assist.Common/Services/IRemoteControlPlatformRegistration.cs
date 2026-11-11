using Microsoft.Extensions.Hosting;

namespace ControlR.Assist.Services;

/// <summary>
/// Registers the platform-provided capture and input services into a session host. Those
/// registrations live in the per-OS desktop client projects, which this assembly cannot reference,
/// so the app that owns the platform reference supplies them.
/// </summary>
public interface IRemoteControlPlatformRegistration
{
  void AddPlatformServices(IHostApplicationBuilder builder);
}
