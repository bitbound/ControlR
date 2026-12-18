namespace ControlR.WebRtc.DataChannels;

// A send that would push BufferedAmount past the limit a channel may hold. Both browser engines
// reject this way instead of dropping the message or closing the channel, so the producer can wait
// for the queue to drain and try the same bytes again.
public sealed class RTCDataChannelSendQueueFullException : InvalidOperationException
{
  public RTCDataChannelSendQueueFullException(string message)
      : base(message)
  {
  }
}
