using ControlR.Assist.ViewModels;
using ControlR.Assist.Views;
using ControlR.Libraries.Avalonia.Services;

namespace ControlR.Assist.Services;

public static class ServiceCollectionExtensions
{
  public static IServiceCollection AddControlrAssist(this IServiceCollection services)
  {
    services.AddControlrAssistCore();

    // Views and view models are registered with plain lambdas rather than the open-generic
    // overloads, which build an expression tree the linker has to guess at.
    services.AddSingleton<AboutViewModel>();
    services.AddSingleton<HomeViewModel>();
    services.AddSingleton<SettingsViewModel>();
    services.AddSingleton<MainWindowViewModel>();
    services.AddSingleton<MainWindow>(provider => new MainWindow(provider.GetRequiredService<MainWindowViewModel>()));

    services.AddSingleton<IThemeProvider, ThemeProvider>();

    // The session host resolves both from the app container. The platform capture and input
    // registrations it needs live in the per-OS desktop client projects, which the Common
    // assembly cannot reference.
    services.AddSingleton<IUiDispatcher, UiDispatcher>();
    services.AddSingleton<IRemoteControlPlatformRegistration, RemoteControlPlatformRegistration>();

    return services;
  }
}
