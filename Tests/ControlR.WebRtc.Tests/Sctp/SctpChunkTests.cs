using System.Buffers.Binary;
using ControlR.WebRtc.Sctp;

namespace ControlR.WebRtc.Tests.Sctp;

public class SctpChunkTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void AbortChunk_WhenTheTagIsReflected_CarriesTheTBit()
  {
    var buffer = new byte[32];
    var causes = new byte[8];
    var causeLength = SctpErrorCause.WriteNoUserData(causes, 77);
    var length = SctpAbortChunk.Encode(buffer, true, causes.AsSpan(0, causeLength));

    Assert.True(SctpPacketCodec.TryReadChunk(buffer.AsMemory(0, length), out var chunk, out _));
    Assert.True(SctpAbortChunk.TryParse(chunk, out var abort));
    Assert.True(abort.ReflectsVerificationTag);
    Assert.Equal(causes.AsSpan(0, causeLength).ToArray(), abort.Causes.ToArray());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void DataChunk_WhenTheUserDataIsNotAMultipleOfFour_PadsWithoutCountingItInTheLength()
  {
    // RFC 9260 section 3.3.1 leaves the padding out of the chunk length.
    var buffer = new byte[64];
    var length = SctpDataChunk.Encode(buffer, 1, 0, 0, 53, [1, 2], true, true, false);

    Assert.Equal(20, length);
    Assert.Equal(18, BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(2)));
    Assert.Equal(0, buffer[18]);
    Assert.Equal(0, buffer[19]);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void DataChunk_WhenWrittenAndRead_KeepsEveryFieldAndItsFlags()
  {
    var buffer = new byte[64];
    var length = SctpDataChunk.Encode(buffer, 0x11223344, 5, 9, 51, [1, 2, 3], true, false, true);

    Assert.Equal(20, length);
    Assert.True(SctpPacketCodec.TryReadChunk(buffer.AsMemory(0, length), out var chunk, out _));
    Assert.True(SctpDataChunk.TryParse(chunk, out var data));
    Assert.Equal(0x11223344u, data.Tsn);
    Assert.Equal(5, data.StreamId);
    Assert.Equal(9, data.StreamSequenceNumber);
    Assert.Equal(51u, data.PayloadProtocolIdentifier);
    Assert.Equal(new byte[] { 1, 2, 3 }, data.Payload.ToArray());
    Assert.True(data.Beginning);
    Assert.False(data.Ending);
    Assert.True(data.Unordered);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void ErrorCause_WhenAnInvalidStreamIdentifierIsWritten_ReadsBackTheStream()
  {
    var causes = new byte[16];
    var length = SctpErrorCause.WriteInvalidStreamIdentifier(causes, 4321);

    Assert.True(SctpParameterCodec.TryRead(causes.AsMemory(0, length), out var cause, out _));
    Assert.Equal((SctpParameterType)(ushort)SctpErrorCauseCode.InvalidStreamIdentifier, cause.Type);
    Assert.Equal(4321, BinaryPrimitives.ReadUInt16BigEndian(cause.Value.Span));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void InitChunk_WhenWrittenAndRead_KeepsEveryField()
  {
    var buffer = new byte[64];
    var length = SctpInitChunk.Encode(buffer, SctpChunkType.InitAcknowledgement, 0xAABBCCDD, 65536, 10, 20, 99, []);

    Assert.True(SctpPacketCodec.TryReadChunk(buffer.AsMemory(0, length), out var chunk, out _));
    Assert.True(SctpInitChunk.TryParse(chunk, out var init));
    Assert.Equal(SctpChunkType.InitAcknowledgement, chunk.Type);
    Assert.Equal(0xAABBCCDDu, init.InitiateTag);
    Assert.Equal(65536u, init.AdvertisedReceiverWindowCredit);
    Assert.Equal(10, init.OutboundStreams);
    Assert.Equal(20, init.InboundStreams);
    Assert.Equal(99u, init.InitialTsn);
    Assert.True(init.Parameters.IsEmpty);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void SackChunk_WhenTheGapBlockCountRunsPastTheChunk_ReturnsFalse()
  {
    var buffer = new byte[64];
    var length = SctpSackChunk.Encode(buffer, 1, 1500, [], []);
    BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(12), 4);

    Assert.True(SctpPacketCodec.TryReadChunk(buffer.AsMemory(0, length), out var chunk, out _));
    Assert.False(SctpSackChunk.TryParse(chunk, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void SackChunk_WhenWrittenAndRead_KeepsTheGapBlocksAndTheDuplicates()
  {
    var buffer = new byte[64];
    SctpGapAckBlock[] blocks = [new SctpGapAckBlock(2, 3), new SctpGapAckBlock(5, 5)];
    uint[] duplicates = [19, 19];
    var length = SctpSackChunk.Encode(buffer, 12, 4660, blocks, duplicates);

    Assert.True(SctpPacketCodec.TryReadChunk(buffer.AsMemory(0, length), out var chunk, out _));
    Assert.True(SctpSackChunk.TryParse(chunk, out var sack));
    Assert.Equal(12u, sack.CumulativeTsnAck);
    Assert.Equal(4660u, sack.AdvertisedReceiverWindowCredit);
    Assert.Equal(blocks, sack.GapAckBlocks);
    Assert.Equal(duplicates, sack.DuplicateTsns);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void ShutdownChunk_WhenWrittenAndRead_KeepsTheCumulativePoint()
  {
    var buffer = new byte[16];
    var length = SctpShutdownChunk.Encode(buffer, 4242);

    Assert.Equal(8, length);
    Assert.True(SctpPacketCodec.TryReadChunk(buffer.AsMemory(0, length), out var chunk, out _));
    Assert.True(SctpShutdownChunk.TryParse(chunk, out var shutdown));
    Assert.Equal(4242u, shutdown.CumulativeTsnAck);
  }
}
