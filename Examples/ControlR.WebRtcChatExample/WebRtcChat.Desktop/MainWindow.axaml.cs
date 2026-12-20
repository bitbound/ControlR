using Avalonia.Controls;
using Avalonia.Input;

namespace ControlR.WebRtcChatExample.Desktop;

public partial class MainWindow : Window
{
  public MainWindow()
  {
    InitializeComponent();
  }

  private void OnInputKeyDown(object? sender, KeyEventArgs e)
  {
    if (e.Key == Key.Enter && DataContext is MainViewModel viewModel && viewModel.SendCommand.CanExecute(null))
    {
      viewModel.SendCommand.Execute(null);
    }
  }
}
