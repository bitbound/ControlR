using ControlR.Assist.Services;
using ControlR.DesktopClient.Common.ServiceInterfaces;
using ControlR.DesktopClient.Common.Services;
using ControlR.Libraries.Avalonia.Services;
using ControlR.Libraries.Shared.Services.Locks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using Serilog.Extensions.Logging;

namespace ControlR.Assist.Tests;

public class AssistSessionHostFactoryTests
{
  [Fact]
  public void CreateSessionHost_BuildsAValidatedDependencyGraph()
  {
    var factory = CreateFactory();

    // Reaching this line means ValidateOnBuild accepted the graph, so every service the session host
    // needs is registered by AddCommonRemoteControlServices or forwarded from the app container.
    using var host = factory.CreateSessionHost(new AssistSessionRequest(
      new Uri("https://server.example.com"),
      Guid.NewGuid(),
      "access-token",
      "Viewer"));

    Assert.NotNull(host.Services);
  }

  [Fact]
  public void CreateSessionHost_RegistersTheAppLoggerSoSessionLinesReachTheLogFile()
  {
    var factory = CreateFactory();

    using var host = factory.CreateSessionHost(new AssistSessionRequest(
      new Uri("https://server.example.com"),
      Guid.NewGuid(),
      "access-token",
      "Viewer"));

    // Without this the session host carries only the default console and debug providers, so
    // ViewerCommandGate's dropped-request lines never reach the log file.
    Assert.Contains(host.Services.GetServices<ILoggerProvider>(), p => p is SerilogLoggerProvider);
  }

  private static AssistSessionHostFactory CreateFactory()
  {
    var appServices = new ServiceCollection()
      .AddLogging()
      .AddSingleton<IUiDispatcher, UiDispatcher>()
      .AddSingleton<IAsyncLock, KeyedLock>()
      .BuildServiceProvider();

    return new AssistSessionHostFactory(
      appServices.GetRequiredService<ILoggerFactory>(),
      appServices.GetRequiredService<IUiDispatcher>(),
      appServices.GetRequiredService<IAsyncLock>(),
      new FakePlatformRegistration());
  }

  // Stands in for AddRemoteControlPlatformServices in ControlR.DesktopClient.Windows, .Mac, or
  // .Linux. Those projects carry the real capture and input types, and the Common assembly cannot
  // reference them, so the graph is satisfied with fakes here.
  private sealed class FakePlatformRegistration : IRemoteControlPlatformRegistration
  {
    public void AddPlatformServices(IHostApplicationBuilder builder)
    {
      builder.Services
        .AddSingleton(Mock.Of<ICaptureMetrics>())
        .AddSingleton(Mock.Of<IClipboardManager>())
        .AddSingleton(Mock.Of<IDisplayManager>())
        .AddSingleton(Mock.Of<IInputSimulator>())
        .AddSingleton(Mock.Of<IScreenGrabber>())
        .AddSingleton(Mock.Of<IScreenGrabberFactory>());
    }
  }
}
