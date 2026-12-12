
namespace ControlR.Web.Server.Services.Assist;

/// <summary>
/// Thrown by <see cref="IAssistSessionCache.Create"/> when the global session cap is hit.
/// Session creation is anonymous, so the cap is the backpressure against memory exhaustion.
/// </summary>
public sealed class AssistSessionCapacityExceededException : Exception
{
  public AssistSessionCapacityExceededException()
    : base("The assist session capacity has been reached.")
  {
  }
}
