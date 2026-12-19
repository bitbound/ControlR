using System.Buffers.Binary;

namespace ControlR.WebRtc.Turn;

// The ChannelData message of RFC 8656 section 12.4: a channel number, a length that excludes
// the header, then the application data. UDP needs no padding after it.
internal static class TurnChannelData
{
  internal const int HeaderLength = 4;

  internal static bool TryRead(ReadOnlySpan<byte> datagram, out ushort channel, out ReadOnlySpan<byte> data)
  {
    channel = 0;
    data = [];
    if (datagram.Length < HeaderLength)
    {
      return false;
    }

    var length = BinaryPrimitives.ReadUInt16BigEndian(datagram[2..]);
    if (datagram.Length < HeaderLength + length)
    {
      return false;
    }

    channel = BinaryPrimitives.ReadUInt16BigEndian(datagram);
    data = datagram.Slice(HeaderLength, length);
    return true;
  }

  internal static void Write(Span<byte> destination, ushort channel, ReadOnlySpan<byte> data)
  {
    if (data.Length > ushort.MaxValue)
    {
      throw new ArgumentOutOfRangeException(nameof(data), "A ChannelData payload cannot exceed 65535 bytes. RFC 8656 section 12.4.");
    }

    BinaryPrimitives.WriteUInt16BigEndian(destination, channel);
    BinaryPrimitives.WriteUInt16BigEndian(destination[2..], (ushort)data.Length);
    data.CopyTo(destination[HeaderLength..]);
  }
}
