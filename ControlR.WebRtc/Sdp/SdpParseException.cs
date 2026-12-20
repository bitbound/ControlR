namespace ControlR.WebRtc.Sdp;

public sealed class SdpParseException(string message, Exception? innerException = null) : Exception(message, innerException);
