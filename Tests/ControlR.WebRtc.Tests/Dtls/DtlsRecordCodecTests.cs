using ControlR.WebRtc.Dtls;

namespace ControlR.WebRtc.Tests.Dtls;

public class DtlsRecordCodecTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void Encode_TryRead_RoundTripsEveryHeaderFieldAndTheFragment()
  {
    var fragment = new byte[] { 1, 2, 3 };
    const ulong SequenceNumber = 0x0000_0000_FFFF_FFFE;

    var datagram = DtlsRecordCodec.Encode(DtlsContentType.Handshake, 1, SequenceNumber, fragment);

    Assert.Equal(new byte[] { 22, 254, 253, 0, 1, 0, 0, 255, 255, 255, 254, 0, 3, 1, 2, 3 }, datagram);
    Assert.True(DtlsRecordCodec.TryRead(datagram, out var record, out var consumed));
    Assert.Equal(DtlsContentType.Handshake, record.Type);
    Assert.Equal(1, record.Epoch);
    Assert.Equal(SequenceNumber, record.SequenceNumber);

    // RFC 6347 section 4.1.2.1 makes the 64-bit MAC input the epoch followed by the 48-bit sequence.
    Assert.Equal((1ul << 48) | SequenceNumber, record.AuthenticationSequence);
    Assert.Equal(fragment, record.Fragment.ToArray());
    Assert.Equal(datagram.Length, consumed);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData(0, false)]
  [InlineData(3, false)]
  [InlineData(19, false)]
  [InlineData(20, true)]
  [InlineData(22, true)]
  [InlineData(63, true)]
  [InlineData(64, false)]
  [InlineData(128, false)]
  public void IsDtlsDatagram_MatchesTheRangeRfc7983Section7RoutesToDtls(byte firstByte, bool expected)
  {
    Assert.Equal(expected, DtlsRecordCodec.IsDtlsDatagram([firstByte, 254, 253]));
    Assert.False(DtlsRecordCodec.IsDtlsDatagram([]));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryRead_WhenADatagramHoldsTwoRecords_ReadsThemConsecutively()
  {
    var alert = DtlsRecordCodec.Encode(DtlsContentType.Alert, 0, 0, [1, 0]);
    var data = DtlsRecordCodec.Encode(DtlsContentType.ApplicationData, 1, 7, [9]);
    byte[] datagram = [.. alert, .. data];

    Assert.True(DtlsRecordCodec.TryRead(datagram, out var first, out var firstConsumed));
    Assert.Equal(DtlsContentType.Alert, first.Type);
    Assert.Equal(alert.Length, firstConsumed);

    Assert.True(DtlsRecordCodec.TryRead(datagram[firstConsumed..], out var second, out var secondConsumed));
    Assert.Equal(DtlsContentType.ApplicationData, second.Type);
    Assert.Equal(1, second.Epoch);
    Assert.Equal(7ul, second.SequenceNumber);
    Assert.Equal(datagram.Length, firstConsumed + secondConsumed);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryRead_WhenARecordIsLabelledDtls10_AsAHelloVerifyRequestMayBe_StillReadsIt()
  {
    var datagram = DtlsRecordCodec.Encode(DtlsContentType.Handshake, 0, 3, [1]);
    datagram[2] = 255;

    Assert.True(DtlsRecordCodec.TryRead(datagram, out var record, out _));
    Assert.Equal(DtlsVersion.Dtls10, record.Version);
    Assert.Equal(3ul, record.SequenceNumber);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryRead_WhenTheRecordIsMalformed_ReturnsFalse()
  {
    var valid = DtlsRecordCodec.Encode(DtlsContentType.Alert, 0, 0, [1, 0]);

    var truncated = valid[..(valid.Length - 1)];
    Assert.False(DtlsRecordCodec.TryRead(truncated, out _, out _));

    var empty = Array.Empty<byte>();
    Assert.False(DtlsRecordCodec.TryRead(empty, out _, out _));

    byte[] With(byte index, byte value)
    {
      var copy = (byte[])valid.Clone();
      copy[index] = value;
      return copy;
    }

    // RFC 6347 section 4.1 gives records version { 254, 253 }, or { 254, 255 } per section 4.2.1, and a content type of 20 through 23.
    Assert.False(DtlsRecordCodec.TryRead(With(1, 253), out _, out _));
    Assert.False(DtlsRecordCodec.TryRead(With(0, 19), out _, out _));
    Assert.False(DtlsRecordCodec.TryRead(With(0, 24), out _, out _));

    // A length that reaches past the datagram.
    Assert.False(DtlsRecordCodec.TryRead(With(11, 255), out _, out _));
  }
}
