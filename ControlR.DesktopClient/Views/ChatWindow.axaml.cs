using Avalonia.Controls;
using Avalonia.Input;

namespace ControlR.DesktopClient;

public partial class ChatWindow : Window
{
  public ChatWindow()
  {
    DataContext = StaticServiceProvider.Instance.GetRequiredService<IChatWindowViewModel>();
    InitializeComponent();
    ViewModel.MessagesChanged += HandleMessagesChanged;
  }

  public IChatWindowViewModel ViewModel =>
      DataContext as IChatWindowViewModel
      ?? throw new InvalidOperationException("DataContext is not set.");

  protected override async void OnClosed(EventArgs e)
  {
    await ViewModel.HandleChatWindowClosed();
    ViewModel.MessagesChanged -= HandleMessagesChanged;
    base.OnClosed(e);
  }

  private void HandleMessagesChanged(object? sender, EventArgs e)
  {
    _messagesScrollViewer.ScrollToEnd();
  }

  private async void OnTextBoxKeyDown(object? sender, KeyEventArgs e)
  {
    if (e.Key == Key.Enter)
    {
      // If Shift is pressed, allow default behavior (new line)
      if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
      {
        ViewModel.NewMessage += Environment.NewLine;
        _chatInputTextBox.SelectionStart = ViewModel.NewMessage.Length;
        _chatInputTextBox.SelectionEnd = ViewModel.NewMessage.Length;
        return; // Let the TextBox handle Shift+Enter for new line
      }

      e.Handled = true;
      await ViewModel.SendMessage();
    }
  }
}