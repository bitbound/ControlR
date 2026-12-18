using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ControlR.DesktopClient.ViewModels.Mac;

namespace ControlR.DesktopClient.Views.Mac;

public partial class PermissionsViewMac : UserControl
{
  private Window? _mainWindow;
  private DispatcherTimer? _refreshTimer;

  public PermissionsViewMac()
  {
    InitializeComponent();
  }

  public PermissionsViewMac(IPermissionsViewModelMac viewModel)
  {
    DataContext = viewModel;
    InitializeComponent();
    Loaded += ViewLoaded;
    Unloaded += ViewUnloaded;
    _mainWindow = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    if (_mainWindow is null)
    {
      return;
    }

    _mainWindow.Activated += MainWindowActivated;
  }

  private void MainWindowActivated(object? sender, EventArgs e)
  {
    if (DataContext is not IPermissionsViewModelMac viewModel)
    {
      return;
    }

    viewModel.RefreshPermissionStatus();
  }

  private void RefreshTimerTick(object? sender, EventArgs e)
  {
    if (DataContext is IPermissionsViewModelMac viewModel)
    {
      viewModel.RefreshPermissionStatus();
    }
  }

  private void ViewLoaded(object? sender, RoutedEventArgs e)
  {
    _refreshTimer = new DispatcherTimer
    {
      Interval = TimeSpan.FromSeconds(2)
    };
    _refreshTimer.Tick += RefreshTimerTick;
    _refreshTimer.Start();
  }

  private void ViewUnloaded(object? sender, RoutedEventArgs e)
  {
    _refreshTimer?.Stop();
    _refreshTimer = null;

    if (_mainWindow is not null)
    {
      _mainWindow.Activated -= MainWindowActivated;
    }
  }
}