using ControlR.WebRtc.Dtls;

namespace ControlR.WebRtc.Tests.Dtls;

public class DtlsHandshakeCodecTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void Encode_TryRead_RoundTripsTheFragmentHeaderOfRfc6347Section422()
  {
    var fragment = new byte[] { 7, 8 };
    var buffer = new byte[DtlsHandshakeCodec.HeaderLength + fragment.Length];
    const ushort MessageSequence = 517;

    // The second fragment of a 10-byte message starting at offset 3.
    var written = DtlsHandshakeCodec.Encode(buffer, DtlsHandshakeType.Certificate, MessageSequence, 3, fragment, 10);

    Assert.Equal(buffer.Length, written);
    Assert.Equal(new byte[] { 11, 0, 0, 10, 2, 5, 0, 0, 3, 0, 0, 2, 7, 8 }, buffer);
    Assert.True(DtlsHandshakeCodec.TryRead(buffer, 41, out var parsed, out var consumed));
    Assert.Equal(DtlsHandshakeType.Certificate, parsed.Type);
    Assert.Equal(10, parsed.Length);
    Assert.Equal(MessageSequence, parsed.MessageSequence);
    Assert.Equal(3, parsed.FragmentOffset);
    Assert.Equal(fragment, parsed.Body.ToArray());
    Assert.Equal(41ul, parsed.RecordSequence);
    Assert.Equal(buffer.Length, consumed);
  }

  // RFC 5246 section 7.4 and RFC 6347 section 4.2.1. Both sides of this stack once agreed on
  // wrong values and passed every self-test while OpenSSL's Certificate message was dropped.
  [OptInFact("ControlR_RunWebRtcTests")]
  public void HandshakeType_MatchesTheWireValuesOfRfc5246Section74AndRfc6347Section421()
  {
    Assert.Equal(0, (int)DtlsHandshakeType.HelloRequest);
    Assert.Equal(1, (int)DtlsHandshakeType.ClientHello);
    Assert.Equal(2, (int)DtlsHandshakeType.ServerHello);
    Assert.Equal(3, (int)DtlsHandshakeType.HelloVerifyRequest);
    Assert.Equal(11, (int)DtlsHandshakeType.Certificate);
    Assert.Equal(12, (int)DtlsHandshakeType.ServerKeyExchange);
    Assert.Equal(13, (int)DtlsHandshakeType.CertificateRequest);
    Assert.Equal(14, (int)DtlsHandshakeType.ServerHelloDone);
    Assert.Equal(15, (int)DtlsHandshakeType.CertificateVerify);
    Assert.Equal(16, (int)DtlsHandshakeType.ClientKeyExchange);
    Assert.Equal(20, (int)DtlsHandshakeType.Finished);

    for (var value = 0; value <= 255; value++)
    {
      Assert.Equal(value is <= 3 or >= 11 and <= 16 or 20, DtlsHandshakeCodec.IsHandshakeType((byte)value));
    }
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryRead_WhenTheFragmentContradictsItsMessage_ReturnsFalse()
  {
    var buffer = new byte[DtlsHandshakeCodec.HeaderLength + 2];
    _ = DtlsHandshakeCodec.Encode(buffer, DtlsHandshakeType.Finished, 0, 0, [1, 2], 4);

    // A fragment that starts where its 4-byte message ends.
    var overflowing = (byte[])buffer.Clone();
    overflowing[8] = 3;
    Assert.False(DtlsHandshakeCodec.TryRead(overflowing, 0, out _, out _));

    // A fragment whose body the record does not hold.
    var shortBody = buffer[..(buffer.Length - 1)];
    Assert.False(DtlsHandshakeCodec.TryRead(shortBody, 0, out _, out _));

    // A message longer than this stack will buffer.
    var oversized = (byte[])buffer.Clone();
    oversized[1] = 1;
    Assert.False(DtlsHandshakeCodec.TryRead(oversized, 0, out _, out _));

    // No handshake type outside RFC 5246 section 7.4 and hello_verify_request exists here.
    var unknownType = (byte[])buffer.Clone();
    unknownType[0] = 21;
    Assert.False(DtlsHandshakeCodec.TryRead(unknownType, 0, out _, out _));
  }
}
