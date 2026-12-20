using ControlR.WebRtc.Sctp;

namespace ControlR.WebRtc.Tests.Sctp;

public class SctpPacketCodecTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void Encode_WhenGivenTheFieldsOfTheReferenceInit_ProducesTheBytesTheRfcAppendixProduced()
  {
    // RFC 9260 Appendix A sample code, compiled outside this repository, encoded an INIT with
    // these fields into these bytes.
    var expected = Convert.FromHexString("1388138800000000EB730B4C01000014DEADBEEF00100000FFFFFFFF0000002A");
    var packet = new byte[expected.Length];
    var length = SctpPacketCodec.WriteHeader(packet, 5000, 5000, 0);
    length += SctpInitChunk.Encode(packet.AsSpan(length), SctpChunkType.Init, 0xDEADBEEF, 0x00100000, 65535, 65535, 42, []);
    SctpPacketCodec.WriteChecksum(packet.AsSpan(0, length));

    Assert.Equal(expected, packet);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void PaddedLength_WhenTheLengthIsNotAMultipleOfFour_RoundsUp()
  {
    Assert.Equal(16, SctpPacketCodec.PaddedLength(13));
    Assert.Equal(12, SctpPacketCodec.PaddedLength(12));
    Assert.Equal(4, SctpPacketCodec.PaddedLength(1));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryReadChunk_WhenTheChunkLengthRunsPastThePacket_ReturnsFalse()
  {
    var chunk = new byte[8];
    chunk[0] = (byte)SctpChunkType.Data;
    chunk[3] = 12;

    Assert.False(SctpPacketCodec.TryReadChunk(chunk, out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryReadChunk_WhenTheLastChunkIsUnpadded_StillReadsItAndStopsAtTheEnd()
  {
    // RFC 9260 section 3.2 lets a receiver accept a chunk whose final padding is missing.
    var chunk = new byte[5];
    chunk[0] = (byte)SctpChunkType.CookieEcho;
    chunk[3] = 5;

    Assert.True(SctpPacketCodec.TryReadChunk(chunk, out var read, out var consumed));
    Assert.Equal(SctpChunkType.CookieEcho, read.Type);
    Assert.Equal(1, read.Value.Length);
    Assert.Equal(5, consumed);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryReadChunk_WhenThePacketHoldsTwoChunks_ReadsThemInOrder()
  {
    var packet = new byte[SctpPacketCodec.HeaderLength + 8];
    var length = SctpPacketCodec.WriteHeader(packet, 5000, 5000, 1);
    length += SctpPacketCodec.WriteChunk(packet.AsSpan(length), SctpChunkType.CookieAcknowledgement, 0, []);
    length += SctpPacketCodec.WriteChunk(packet.AsSpan(length), SctpChunkType.ShutdownAcknowledgement, 0, []);
    SctpPacketCodec.WriteChecksum(packet.AsSpan(0, length));

    Assert.True(SctpPacketCodec.TryRead(packet, out var read));
    Assert.True(SctpPacketCodec.TryReadChunk(read.Chunks, out var first, out var consumed));
    Assert.Equal(SctpChunkType.CookieAcknowledgement, first.Type);
    Assert.True(SctpPacketCodec.TryReadChunk(read.Chunks[consumed..], out var second, out _));
    Assert.Equal(SctpChunkType.ShutdownAcknowledgement, second.Type);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryRead_WhenTheChecksumWasAltered_ReturnsFalse()
  {
    var packet = BuildDataPacket();
    packet[^1] ^= 0xFF;

    Assert.False(SctpPacketCodec.TryRead(packet, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryRead_WhenThePacketCarriesTheFieldsThatWereWritten_ReadsThem()
  {
    var packet = BuildDataPacket();

    Assert.True(SctpPacketCodec.TryRead(packet, out var read));
    Assert.Equal(5000, read.SourcePort);
    Assert.Equal(5001, read.DestinationPort);
    Assert.Equal(0x01020304u, read.VerificationTag);
    Assert.Equal(packet.Length - SctpPacketCodec.HeaderLength, read.Chunks.Length);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryRead_WhenThePacketIsShorterThanTheHeader_ReturnsFalse()
  {
    Assert.False(SctpPacketCodec.TryRead(new byte[SctpPacketCodec.HeaderLength - 1], out _));
  }

  private static byte[] BuildDataPacket()
  {
    var packet = new byte[SctpPacketCodec.HeaderLength + SctpDataChunk.HeaderLength + 4];
    var length = SctpPacketCodec.WriteHeader(packet, 5000, 5001, 0x01020304);
    length += SctpDataChunk.Encode(packet.AsSpan(length), 7, 1, 2, 53, [1, 2, 3, 4], true, true, false);
    SctpPacketCodec.WriteChecksum(packet.AsSpan(0, length));
    return packet;
  }
}
