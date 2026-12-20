using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace ControlR.WebRtcChatExample.Desktop;

public partial class MainWindow : Window
{
  public MainWindow()
  {
    InitializeComponent();
  }

  private async void OnCopyDebugClick(object? sender, RoutedEventArgs e)
  {
    if (sender is not Button button || DataContext is not MainViewModel viewModel)
    {
      return;
    }

    var clipboard = TopLevel.GetTopLevel(button)?.Clipboard;
    if (clipboard is null)
    {
      return;
    }

    var text = string.Join(Environment.NewLine, viewModel.DebugLog);
    try
    {
      await clipboard.SetTextAsync(text);
    }
    catch (Exception)
    {
      return;
    }

    button.Content = $"Copied {viewModel.DebugLog.Count} lines";
    await Task.Delay(1500);
    button.Content = "Copy all";
  }

  private void OnInputKeyDown(object? sender, KeyEventArgs e)
  {
    if (e.Key == Key.Enter && DataContext is MainViewModel viewModel && viewModel.SendCommand.CanExecute(null))
    {
      viewModel.SendCommand.Execute(null);
    }
  }
}
