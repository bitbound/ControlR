using Microsoft.Extensions.Hosting;

#if IS_WINDOWS
using ControlR.DesktopClient.Windows;
#elif IS_MACOS
using ControlR.DesktopClient.Mac;
#elif IS_LINUX
using ControlR.DesktopClient.Linux;
#endif

namespace ControlR.Assist.Services;

/// <summary>
/// Forwards the per-OS capture and input registrations into the assist session host. Those
/// registrations live in the desktop client projects for each operating system, which
/// ControlR.Assist.Common cannot reference from a plain net10.0 project, so the app that owns
/// those references supplies them.
/// </summary>
public sealed class RemoteControlPlatformRegistration : IRemoteControlPlatformRegistration
{
  public void AddPlatformServices(IHostApplicationBuilder builder)
  {
    builder.AddRemoteControlPlatformServices();
  }
}
