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
    DisplayName =
      !string.IsNullOrWhiteSpace(info.DisplayName)
        ? info.DisplayName
        : string.IsNullOrWhiteSpace(info.Email)
          ? Localization.UnknownViewerLabel
          : info.Email;
    Email = info.Email;
    ShowEmail =
      !string.IsNullOrWhiteSpace(Email)
      && !string.Equals(Email, DisplayName, StringComparison.OrdinalIgnoreCase);
    RemoveCommand = new AsyncRelayCommand(() => _controller.RemoveViewerAsync(ViewerId));
  }

  public string DisplayName { get; }
  public string? Email { get; }

  public bool IsViewOnly
  {
    get => _controller.IsViewOnly(ViewerId);
    set => _controller.SetViewOnly(ViewerId, value);
  }

  public IAsyncRelayCommand RemoveCommand { get; }

  /// <summary>
  /// The server falls back to the email when the technician has no display name, so showing both
  /// then duplicates the same text.
  /// </summary>
  public bool ShowEmail { get; }

  public Guid ViewerId { get; }

  /// <summary>
  /// Re-reads the gate after the coordinator reports a change. The gate is the truth, so a toggle for
  /// a viewer who already left cannot stick on screen.
  /// </summary>
  public void Refresh() => OnPropertyChanged(nameof(IsViewOnly));
}
