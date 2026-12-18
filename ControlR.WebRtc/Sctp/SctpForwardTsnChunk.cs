using System.Buffers.Binary;

namespace ControlR.WebRtc.Sctp;

// The FORWARD TSN chunk of RFC 3758 section 3.2, which tells the receiver that the TSNs at or
// below the new cumulative point will never arrive.
internal static class SctpForwardTsnChunk
{
  public const int FixedValueLength = 4;
  public const int StreamEntryLength = 4;

  // Writes the chunk with its padding and returns the number of bytes written.
  public static int Encode(
      Span<byte> destination,
      uint newCumulativeTsn,
      IReadOnlyList<(ushort StreamId, ushort StreamSequenceNumber)> streams)
  {
    var value = new byte[FixedValueLength + (streams.Count * StreamEntryLength)];
    BinaryPrimitives.WriteUInt32BigEndian(value, newCumulativeTsn);
    var offset = FixedValueLength;
    foreach (var (streamId, streamSequenceNumber) in streams)
    {
      BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(offset), streamId);
      BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(offset + 2), streamSequenceNumber);
      offset += StreamEntryLength;
    }

    return SctpPacketCodec.WriteChunk(destination, SctpChunkType.ForwardTsn, 0, value);
  }

  public static bool TryParse(
      SctpChunk chunk,
      out uint newCumulativeTsn,
      out List<(ushort StreamId, ushort StreamSequenceNumber)> streams)
  {
    newCumulativeTsn = 0;
    streams = [];
    if (chunk.Type != SctpChunkType.ForwardTsn
        || chunk.Value.Length < FixedValueLength
        || (chunk.Value.Length - FixedValueLength) % StreamEntryLength != 0)
    {
      return false;
    }

    var value = chunk.Value.Span;
    newCumulativeTsn = BinaryPrimitives.ReadUInt32BigEndian(value);
    for (var offset = FixedValueLength; offset < value.Length; offset += StreamEntryLength)
    {
      streams.Add((
          BinaryPrimitives.ReadUInt16BigEndian(value[offset..]),
          BinaryPrimitives.ReadUInt16BigEndian(value[(offset + 2)..])));
    }

    return true;
  }
}
