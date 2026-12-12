namespace ControlR.Libraries.WebSocketRelay.Common.Sessions;

internal static class Disposer
{
  public static void DisposeAll(params IDisposable?[] disposables)
  {
    foreach (var disposable in disposables)
    {
      try
      {
        disposable?.Dispose();
      }
      catch
      {
        // Intentionally ignored.
      }
    }
  }
}
