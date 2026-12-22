using System.Text;

namespace ControlR.WebRtc.DataChannels;

// One message a data channel delivered. The W3C message event carries either a string or binary
// data, so IsText tells which one Data holds.
public readonly record struct RTCDataChannelMessage(ReadOnlyMemory<byte> Data, bool IsText)
{
  // Decodes a text message. It throws when the message arrived as binary data.
  public string GetText()
  {
    if (!IsText)
    {
      throw new InvalidOperationException("The message arrived as binary data.");
    }

    return Encoding.UTF8.GetString(Data.Span);
  }
}
