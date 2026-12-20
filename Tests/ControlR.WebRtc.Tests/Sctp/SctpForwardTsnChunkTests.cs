using ControlR.WebRtc.Sctp;

namespace ControlR.WebRtc.Tests.Sctp;

public class SctpForwardTsnChunkTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenTheChunkCarriesNoStream_ReadsThePointAlone()
  {
    var buffer = new byte[64];
    var length = SctpForwardTsnChunk.Encode(buffer, 77, []);

    Assert.True(SctpPacketCodec.TryReadChunk(buffer.AsMemory(0, length), out var chunk, out _));
    Assert.True(SctpForwardTsnChunk.TryParse(chunk, out var newCumulativeTsn, out var streams));

    Assert.Equal(77u, newCumulativeTsn);
    Assert.Empty(streams);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenTheChunkCarriesStreams_ReadsThePointAndEveryStream()
  {
    // RFC 3758 section 3.2 puts the new cumulative TSN first and then one stream and stream
    // sequence pair per stream.
    var buffer = new byte[64];
    var length = SctpForwardTsnChunk.Encode(buffer, 1024, [(0, 5), (7, 65535)]);

    Assert.True(SctpPacketCodec.TryReadChunk(buffer.AsMemory(0, length), out var chunk, out _));
    Assert.True(SctpForwardTsnChunk.TryParse(chunk, out var newCumulativeTsn, out var streams));

    Assert.Equal(1024u, newCumulativeTsn);
    Assert.Equal(2, streams.Count);
    Assert.Equal((ushort)0, streams[0].StreamId);
    Assert.Equal((ushort)5, streams[0].StreamSequenceNumber);
    Assert.Equal((ushort)7, streams[1].StreamId);
    Assert.Equal((ushort)65535, streams[1].StreamSequenceNumber);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenTheChunkIsAnotherType_ReturnsFalse()
  {
    var buffer = new byte[64];
    var length = SctpPacketCodec.WriteChunk(buffer, SctpChunkType.Shutdown, 0, new byte[4]);

    Assert.True(SctpPacketCodec.TryReadChunk(buffer.AsMemory(0, length), out var chunk, out _));
    Assert.False(SctpForwardTsnChunk.TryParse(chunk, out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenTheStreamListIsCut_ReturnsFalse()
  {
    // A stream entry is four bytes, so a value that leaves a remainder cannot be a stream list.
    var buffer = new byte[64];
    var length = SctpPacketCodec.WriteChunk(buffer, SctpChunkType.ForwardTsn, 0, new byte[6]);

    Assert.True(SctpPacketCodec.TryReadChunk(buffer.AsMemory(0, length), out var chunk, out _));
    Assert.False(SctpForwardTsnChunk.TryParse(chunk, out _, out _));
  }
}
