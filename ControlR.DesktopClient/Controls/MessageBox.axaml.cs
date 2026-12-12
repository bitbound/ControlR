using Avalonia.Controls;

namespace ControlR.DesktopClient.Controls.Dialogs;

public partial class MessageBox : Window
{
  public MessageBox()
  {
    InitializeComponent();
  }

  public static async Task<MessageBoxResult> Show(string title, string message, MessageBoxButtons type, CancellationToken cancellationToken = default)
  {
    return await Dispatcher.UIThread.InvokeAsync(async () =>
    {
      cancellationToken.ThrowIfCancellationRequested();

      var viewModel = App.ServiceProvider.GetRequiredService<IMessageBoxViewModel>();
      var messageBox = new MessageBox()
      {
        DataContext = viewModel,
        WindowStartupLocation = WindowStartupLocation.CenterScreen,
      };
      viewModel.Title = title;
      viewModel.Message = message;

      switch (type)
      {
        case MessageBoxButtons.Ok:
          viewModel.IsOkButtonVisible = true;
          break;
        case MessageBoxButtons.YesNo:
          viewModel.AreYesNoButtonsVisible = true;
          break;
        default:
          break;
      }

      Task<MessageBoxResult> resultTask;
      if (App.MainWindow.IsVisible)
      {
        messageBox.Owner = App.MainWindow;
        messageBox.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        resultTask = messageBox.ShowDialog<MessageBoxResult>(App.MainWindow);
      }
      else
      {
        resultTask = messageBox.ShowHeadlessDialog<MessageBox, IMessageBoxViewModel, MessageBoxResult>(vm => vm.Result);
      }

      // Close the prompt when the caller cancels so it doesn't linger for a session that's already gone.
      using var registration = cancellationToken.Register(() =>
        Dispatcher.UIThread.Post(() =>
        {
          if (messageBox.IsVisible)
          {
            messageBox.Close();
          }
        }));

      var result = await resultTask;
      cancellationToken.ThrowIfCancellationRequested();
      return result;
    });
  }
}