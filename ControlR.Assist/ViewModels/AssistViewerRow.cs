using CommunityToolkit.Mvvm.Input;
using ControlR.Assist.Services;

namespace ControlR.Assist.ViewModels;

/// <summary>
/// One technician the customer is currently serving. Every control on this row acts on that one
/// viewer, because a session-wide switch would let the first viewer's mode govern everyone who joins
/// after them.
/// </summary>
public sealed class AssistViewerRow : ObservableObject
{
  private readonly AssistSessionCoordinator _controller;

  public AssistViewerRow(AssistSessionCoordinator controller, AssistViewerInfo info)
  {
    _controller = controller;
    ViewerId = info.ViewerId;
    DisplayName = string.IsNullOrWhiteSpace(info.DisplayName)
      ? $"{Localization.UnknownViewerLabel} ({AssistSessionCoordinator.ShortViewerId(info.ViewerId)})"
      : info.DisplayName;
    RemoveCommand = new AsyncRelayCommand(RemoveAsync);
  }

  public string DisplayName { get; }
  public bool IsViewOnly
  {
    get => _controller.IsViewOnly(ViewerId);
    set => _controller.SetViewOnly(ViewerId, value);
  }
  public IAsyncRelayCommand RemoveCommand { get; }
  public Guid ViewerId { get; }

  /// <summary>
  /// Re-reads the gate after the coordinator reports a change. The gate is the truth, so a toggle for
  /// a viewer who already left cannot stick on screen.
  /// </summary>
  public void Refresh() => OnPropertyChanged(nameof(IsViewOnly));

  private async Task RemoveAsync()
  {
    try
    {
      await _controller.RemoveViewerAsync(ViewerId);
    }
    catch (Exception)
    {
      // The coordinator logs the failure on its work queue and reports it through StatusMessage.
      // Swallow it here so a faulted task does not rethrow onto the UI thread and crash the app. The
      // command disallows concurrent execution by default, so a double-click sends one removal.
    }
  }
}
