using ControlR.DesktopClient.Common.ServiceInterfaces;
using ControlR.Libraries.Api.Contracts.Hubs;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Libraries.Serilog;
using ControlR.Libraries.Shared.Services;
using ControlR.Libraries.Shared.Services.Locks;
using ControlR.Libraries.Shared.Services.Processes;
using ControlR.Libraries.Signalr.Client;
using ControlR.Libraries.Signalr.Client.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ControlR.Assist.Services;

public static class AssistCoreServiceCollectionExtensions
{
  /// <summary>
  /// Registers the assist services that have no user interface in them. The app's own
  /// <c>AddControlrAssist</c> calls this and adds the Avalonia types on top.
  /// </summary>
  public static IServiceCollection AddControlrAssistCore(this IServiceCollection services)
  {
    // BootstrapSerilog supplies the sink but not the ILogger<T> registration, so the app container
    // needs AddLogging too. Omitting it leaves every injected logger unresolvable at runtime.
    services.AddLogging();

    // Same sink the desktop client and the agent use, so a support session produces a rolling daily
    // file next to the settings the app already writes.
    var configuration = new ConfigurationBuilder()
      .AddEnvironmentVariables()
      .Build();

    services.BootstrapSerilog(
      configuration,
      AssistSettingsService.LogFilePath,
      TimeSpan.FromDays(7),
      config =>
      {
        if (SystemEnvironment.Instance.IsDebug)
        {
          config.MinimumLevel.Debug();
        }
      });

    services.AddSingleton<IAssistSettingsService, AssistSettingsService>();
    services.AddSingleton<IAssistSessionHostFactory, AssistSessionHostFactory>();

    // The tenant list is read before anything signs in, so it gets its own client rather than the
    // API client the authenticated surfaces use.
    services.AddHttpClient<IAssistTenantListService, AssistTenantListService>();

    // The session host cannot build its platform services without these, and they live in the app
    // container for every app that starts one.
    services.AddSingleton<IAsyncLock, KeyedLock>();
    services.AddSingleton<IProcessManager, ProcessManager>();
    services.AddStronglyTypedSignalrClient<IAssistHub, IAssistHubClient, AssistHubClient>(ServiceLifetime.Singleton);
    services.AddSingleton<INavigationService, NavigationService>();
    services.AddSingleton<IUrlLauncher, UrlLauncher>();
    services.AddSingleton(provider =>
    {
      var coordinator = new AssistSessionCoordinator(
        provider.GetRequiredService<IHubConnection<IAssistHub>>(),
        provider.GetRequiredService<IAssistSessionHostFactory>(),
        provider.GetRequiredService<IAssistSettingsService>(),
        provider.GetRequiredService<IAssistTenantListService>(),
        provider.GetRequiredService<ILogger<AssistSessionCoordinator>>());

      var connection = provider.GetRequiredService<IHubConnection<IAssistHub>>();
      connection.Closed += _ => coordinator.HandleConnectionLost();
      connection.Reconnected += _ => coordinator.HandleReconnected();

      return coordinator;
    });

    return services;
  }
}
