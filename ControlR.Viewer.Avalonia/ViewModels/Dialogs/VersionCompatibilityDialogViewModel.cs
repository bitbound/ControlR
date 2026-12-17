using System.Diagnostics;
using ControlR.Libraries.Avalonia.Controls.Dialogs;
using ControlR.Libraries.Avalonia.ViewModels;
using ControlR.Viewer.Avalonia.Views.Dialogs;

namespace ControlR.Viewer.Avalonia.ViewModels.Dialogs;

public interface IVersionCompatibilityDialogViewModel : IDisposable, IViewReference<VersionCompatibilityDialogView>
{
  IRelayCommand CloseCommand { get; }
  IRelayCommand OpenProjectUrlCommand { get; }
  string ViewerVersionText { get; }
}

public partial class VersionCompatibilityDialogViewModel(
  IDialogProvider dialogProvider,
  ILogger<VersionCompatibilityDialogViewModel> logger) : ViewModelBase<VersionCompatibilityDialogView>, IVersionCompatibilityDialogViewModel
{
  private const string ProjectUrl = "https://github.com/bitbound/ControlR";

  private readonly IDialogProvider _dialogProvider = dialogProvider;
  private readonly ILogger<VersionCompatibilityDialogViewModel> _logger = logger;

  public string ViewerVersionText { get; } = string.Format(
    Resources.VersionCompatibility_ViewerVersion,
    typeof(VersionCompatibilityDialogViewModel).Assembly.GetName().Version);

  [RelayCommand]
  private void Close()
  {
    _dialogProvider.Close();
  }

  [RelayCommand]
  private void OpenProjectUrl()
  {
    try
    {
      Process.Start(new ProcessStartInfo
      {
        FileName = ProjectUrl,
        UseShellExecute = true
      });
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to open the ControlR project URL.");
    }
  }
}
