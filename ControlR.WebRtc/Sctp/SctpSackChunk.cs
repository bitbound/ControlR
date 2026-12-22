using System.Buffers.Binary;

namespace ControlR.WebRtc.Sctp;

// The selective acknowledgement chunk of RFC 9260 section 3.3.4.
internal readonly struct SctpSackChunk
{
  public const int FixedValueLength = 12;

  public SctpSackChunk(
      uint cumulativeTsnAck,
      uint advertisedReceiverWindowCredit,
      IReadOnlyList<SctpGapAckBlock> gapAckBlocks,
      IReadOnlyList<uint> duplicateTsns)
  {
    CumulativeTsnAck = cumulativeTsnAck;
    AdvertisedReceiverWindowCredit = advertisedReceiverWindowCredit;
    GapAckBlocks = gapAckBlocks;
    DuplicateTsns = duplicateTsns;
  }

  public uint AdvertisedReceiverWindowCredit { get; }

  public uint CumulativeTsnAck { get; }

  public IReadOnlyList<uint> DuplicateTsns { get; }

  public IReadOnlyList<SctpGapAckBlock> GapAckBlocks { get; }

  // Writes the chunk with its padding and returns the number of bytes written.
  public static int Encode(
      Span<byte> destination,
      uint cumulativeTsnAck,
      uint advertisedReceiverWindowCredit,
      IReadOnlyList<SctpGapAckBlock> gapAckBlocks,
      IReadOnlyList<uint> duplicateTsns)
  {
    var length = SctpPacketCodec.ChunkHeaderLength + FixedValueLength + (gapAckBlocks.Count + duplicateTsns.Count) * 4;
    if (length > ushort.MaxValue)
    {
      throw new ArgumentOutOfRangeException(nameof(gapAckBlocks), "A SACK chunk cannot be longer than 65535 bytes.");
    }

    destination[0] = (byte)SctpChunkType.SelectiveAcknowledgement;
    destination[1] = 0;
    BinaryPrimitives.WriteUInt16BigEndian(destination[2..], (ushort)length);
    BinaryPrimitives.WriteUInt32BigEndian(destination[4..], cumulativeTsnAck);
    BinaryPrimitives.WriteUInt32BigEndian(destination[8..], advertisedReceiverWindowCredit);
    BinaryPrimitives.WriteUInt16BigEndian(destination[12..], (ushort)gapAckBlocks.Count);
    BinaryPrimitives.WriteUInt16BigEndian(destination[14..], (ushort)duplicateTsns.Count);

    var offset = SctpPacketCodec.ChunkHeaderLength + FixedValueLength;
    foreach (var block in gapAckBlocks)
    {
      BinaryPrimitives.WriteUInt16BigEndian(destination[offset..], block.Start);
      BinaryPrimitives.WriteUInt16BigEndian(destination[(offset + 2)..], block.End);
      offset += 4;
    }

    foreach (var duplicate in duplicateTsns)
    {
      BinaryPrimitives.WriteUInt32BigEndian(destination[offset..], duplicate);
      offset += 4;
    }

    return length;
  }

  public static bool TryParse(SctpChunk chunk, out SctpSackChunk sack)
  {
    sack = default;
    if (chunk.Type != SctpChunkType.SelectiveAcknowledgement || chunk.Value.Length < FixedValueLength)
    {
      return false;
    }

    var value = chunk.Value.Span;
    var gapCount = BinaryPrimitives.ReadUInt16BigEndian(value[8..]);
    var duplicateCount = BinaryPrimitives.ReadUInt16BigEndian(value[10..]);
    // RFC 9260 section 3.3.4 gives the SACK a size the gap and duplicate counts fully determine,
    // so trailing bytes mean a malformed chunk.
    if (chunk.Value.Length != FixedValueLength + (gapCount + duplicateCount) * 4)
    {
      return false;
    }

    var gapAckBlocks = new SctpGapAckBlock[gapCount];
    var offset = FixedValueLength;
    for (var index = 0; index < gapCount; index++)
    {
      gapAckBlocks[index] = new SctpGapAckBlock(
          BinaryPrimitives.ReadUInt16BigEndian(value[offset..]),
          BinaryPrimitives.ReadUInt16BigEndian(value[(offset + 2)..]));
      offset += 4;
    }

    var duplicateTsns = new uint[duplicateCount];
    for (var index = 0; index < duplicateCount; index++)
    {
      duplicateTsns[index] = BinaryPrimitives.ReadUInt32BigEndian(value[offset..]);
      offset += 4;
    }

    sack = new SctpSackChunk(
        BinaryPrimitives.ReadUInt32BigEndian(value),
        BinaryPrimitives.ReadUInt32BigEndian(value[4..]),
        gapAckBlocks,
        duplicateTsns);
    return true;
  }
}
