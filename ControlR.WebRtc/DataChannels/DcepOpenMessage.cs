using System.Buffers.Binary;
using System.Text;

namespace ControlR.WebRtc.DataChannels;

// The DATA_CHANNEL_OPEN message of RFC 8832 section 5.1.
internal readonly record struct DcepOpenMessage(
    DcepChannelType ChannelType,
    ushort Priority,
    uint ReliabilityParameter,
    string Label,
    string Protocol)
{
  public const int HeaderLength = 12;

  public static int Encode(
      Span<byte> destination,
      DcepChannelType channelType,
      ushort priority,
      uint reliabilityParameter,
      string label,
      string protocol)
  {
    var labelBytes = Encoding.UTF8.GetBytes(label);
    var protocolBytes = Encoding.UTF8.GetBytes(protocol);
    if (labelBytes.Length > ushort.MaxValue)
    {
      throw new ArgumentException("A DCEP label cannot be longer than 65535 bytes.", nameof(label));
    }

    if (protocolBytes.Length > ushort.MaxValue)
    {
      throw new ArgumentException("A DCEP protocol cannot be longer than 65535 bytes.", nameof(protocol));
    }

    destination[0] = (byte)DcepMessageType.DataChannelOpen;
    destination[1] = (byte)channelType;
    BinaryPrimitives.WriteUInt16BigEndian(destination[2..], priority);
    BinaryPrimitives.WriteUInt32BigEndian(destination[4..], reliabilityParameter);
    BinaryPrimitives.WriteUInt16BigEndian(destination[8..], (ushort)labelBytes.Length);
    BinaryPrimitives.WriteUInt16BigEndian(destination[10..], (ushort)protocolBytes.Length);
    labelBytes.CopyTo(destination[HeaderLength..]);
    protocolBytes.CopyTo(destination[(HeaderLength + labelBytes.Length)..]);
    return HeaderLength + labelBytes.Length + protocolBytes.Length;
  }

  public static bool TryParse(ReadOnlySpan<byte> payload, out DcepOpenMessage message)
  {
    message = default;
    if (payload.Length < HeaderLength || payload[0] != (byte)DcepMessageType.DataChannelOpen)
    {
      return false;
    }

    var channelType = (DcepChannelType)payload[1];

    // RFC 8832 section 8.2.2 reserves every channel type outside the six it assigns.
    if (!Enum.IsDefined(typeof(DcepChannelType), channelType))
    {
      return false;
    }

    var labelLength = BinaryPrimitives.ReadUInt16BigEndian(payload[8..]);
    var protocolLength = BinaryPrimitives.ReadUInt16BigEndian(payload[10..]);

    // The message ends after the protocol, so trailing bytes mark a malformed open.
    if (payload.Length != HeaderLength + labelLength + protocolLength)
    {
      return false;
    }

    message = new DcepOpenMessage(
        channelType,
        BinaryPrimitives.ReadUInt16BigEndian(payload[2..]),
        BinaryPrimitives.ReadUInt32BigEndian(payload[4..]),
        Encoding.UTF8.GetString(payload.Slice(HeaderLength, labelLength)),
        Encoding.UTF8.GetString(payload.Slice(HeaderLength + labelLength, protocolLength)));
    return true;
  }
}
