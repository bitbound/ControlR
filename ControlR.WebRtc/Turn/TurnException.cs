using ControlR.WebRtc.Stun;

namespace ControlR.WebRtc.Turn;

public sealed class TurnException : Exception
{
  public TurnException(string message, StunErrorCode? errorCode = null)
      : base(message)
  {
    ErrorCode = errorCode;
  }

  public StunErrorCode? ErrorCode { get; }
}
