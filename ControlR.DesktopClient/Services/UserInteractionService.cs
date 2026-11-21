namespace ControlR.DesktopClient.Services;

public class UserInteractionService(IDialogProvider dialogProvider) : IUserInteractionService
{
  private readonly IDialogProvider _dialogProvider = dialogProvider;

  public async Task<bool> ShowConsentDialog(string requesterName, CancellationToken cancellationToken)
  {
    // Ensure we are on the UI thread
    return await Dispatcher.UIThread.InvokeAsync(async () =>
    {
      var result = await _dialogProvider.ShowMessageBox(
        Localization.RemoteControlRequestTitle,
        string.Format(Localization.RemoteControlRequestMessage, requesterName),
        MessageBoxButtons.YesNo,
        cancellationToken);

      return result == MessageBoxResult.Yes;
    });
  }
}
