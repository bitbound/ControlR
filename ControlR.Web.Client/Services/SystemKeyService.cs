using System.Net.WebSockets;
using ControlR.Libraries.Shared.Services.StateManagement;

namespace ControlR.Web.Client.Services;

public interface ISystemKeyService
{
  bool AreModifiersHeld { get; }
  IReadOnlyList<SystemKey> HeldModifiers { get; }
  void Clear();
  void Hold(SystemKey modifier);
  IDisposable OnStateChanged(Func<Task> callback);
  Task<bool> Release(SystemKey modifier, CancellationToken cancellationToken);
  Task<bool> SendKey(SystemKey key, CancellationToken cancellationToken);
  Task<bool> SendKey(string key, string? code, CancellationToken cancellationToken);
}

/// <summary>
/// Holds the modifier buttons the viewer has toggled and turns them into key events. Toggling a
/// modifier sends nothing, because the end user on the remote device may be typing at the same
/// time. The strokes only reach the remote when a key is pressed alongside them.
/// </summary>
internal class SystemKeyService(
  IViewerRemoteControlStream stream,
  IRemoteControlState remoteControlState,
  ILogger<ObservableState> logger) : ObservableState(logger), ISystemKeyService
{
  private readonly List<SystemKey> _heldModifiers = [];

  public bool AreModifiersHeld => _heldModifiers.Count > 0;
  public IReadOnlyList<SystemKey> HeldModifiers => _heldModifiers;

  public void Clear()
  {
    if (_heldModifiers.Count == 0)
    {
      return;
    }

    _heldModifiers.Clear();
    _ = NotifyStateChanged();
  }

  public void Hold(SystemKey modifier)
  {
    if (_heldModifiers.Contains(modifier))
    {
      return;
    }

    _heldModifiers.Add(modifier);
    _ = NotifyStateChanged();
  }

  public async Task<bool> Release(SystemKey modifier, CancellationToken cancellationToken)
  {
    if (!_heldModifiers.Remove(modifier))
    {
      return true;
    }

    _ = NotifyStateChanged();

    if (_heldModifiers.Count > 0)
    {
      return true;
    }

    // Untoggling the only held modifier without pressing anything else taps that key on the remote.
    return await SendSequence(modifier.Strokes, [], cancellationToken);
  }

  public async Task<bool> SendKey(SystemKey key, CancellationToken cancellationToken)
  {
    if (key.Strokes.Count == 0)
    {
      return false;
    }

    return await SendHeldAndKeys(key.Strokes, cancellationToken);
  }

  public async Task<bool> SendKey(string key, string? code, CancellationToken cancellationToken)
  {
    if (string.IsNullOrEmpty(key))
    {
      return false;
    }

    return await SendHeldAndKeys([new KeyStroke(key, code ?? string.Empty)], cancellationToken);
  }

  private bool CanSend()
  {
    return !remoteControlState.IsViewOnlyEnabled && stream.State == WebSocketState.Open;
  }

  private async Task ResetRemoteKeyboard(CancellationToken cancellationToken)
  {
    try
    {
      await stream.SendKeyboardStateReset(cancellationToken);
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while resetting the remote keyboard state.");
    }
  }

  private async Task<bool> SendHeldAndKeys(IReadOnlyList<KeyStroke> keys, CancellationToken cancellationToken)
  {
    var modifiers = _heldModifiers.SelectMany(x => x.Strokes).ToArray();
    _heldModifiers.Clear();
    _ = NotifyStateChanged();

    return await SendSequence(modifiers, keys, cancellationToken);
  }

  private async Task<bool> SendSequence(
    IReadOnlyList<KeyStroke> modifiers,
    IReadOnlyList<KeyStroke> keys,
    CancellationToken cancellationToken)
  {
    if (!CanSend())
    {
      return false;
    }

    using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    cts.CancelAfter(TimeSpan.FromSeconds(5));

    // Cleanup gets its own deadline. A press phase that spends the budget must not cancel the key-ups.
    using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

    var heldStrokes = new List<KeyStroke>();
    var isComplete = false;

    try
    {
      foreach (var modifier in modifiers)
      {
        heldStrokes.Add(modifier);
        if (!await SendStroke(modifier, true, heldStrokes, cts.Token))
        {
          return false;
        }
      }

      isComplete = true;
      foreach (var key in keys)
      {
        heldStrokes.Add(key);
        if (await SendStroke(key, true, heldStrokes, cts.Token) &&
            await SendStroke(key, false, heldStrokes, cts.Token))
        {
          heldStrokes.RemoveAt(heldStrokes.Count - 1);
          continue;
        }

        isComplete = false;
        break;
      }
    }
    finally
    {
      // Whatever was pressed is released even when the sequence broke, so a lost session cannot
      // strand a modifier on the remote device.
      for (var i = heldStrokes.Count - 1; i >= 0; i--)
      {
        var stroke = heldStrokes[i];
        heldStrokes.RemoveAt(i);
        await SendStroke(stroke, false, heldStrokes, cleanupCts.Token);
      }

      if (!isComplete)
      {
        await ResetRemoteKeyboard(cleanupCts.Token);
      }
    }

    return isComplete;
  }

  private async Task<bool> SendStroke(
    KeyStroke stroke,
    bool isPressed,
    IReadOnlyList<KeyStroke> heldStrokes,
    CancellationToken cancellationToken)
  {
    if (!CanSend())
    {
      return false;
    }

    // The flags mirror what a browser reports. A modifier's own keydown carries it and its keyup
    // does not. AltGr has no flag on the wire, and the remote chooses between typing text and
    // sending a key event from these modifiers, so a held AltGr arrives as Alt to keep the chord
    // on the key event path.
    var heldKeys = heldStrokes.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
    var modifiers = new KeyEventModifiersDto(
      heldKeys.Contains(nameof(KeyStroke.Control)),
      heldKeys.Contains(nameof(KeyStroke.Shift)),
      heldKeys.Contains(nameof(KeyStroke.Alt)) || heldKeys.Contains(nameof(KeyStroke.AltGraph)),
      heldKeys.Contains(nameof(KeyStroke.Meta)));

    await stream.SendKeyEvent(
      stroke.Key,
      stroke.Code,
      isPressed,
      remoteControlState.KeyboardInputMode,
      modifiers,
      cancellationToken);

    return CanSend();
  }
}
