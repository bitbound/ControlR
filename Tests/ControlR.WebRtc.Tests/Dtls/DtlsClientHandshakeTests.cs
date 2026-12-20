using System.Security.Cryptography;
using ControlR.WebRtc.Dtls;

namespace ControlR.WebRtc.Tests.Dtls;

public class DtlsClientHandshakeTests
{
  private const int MaxFragmentLength = 1100;

  [OptInFact("ControlR_RunWebRtcTests")]
  public void HandleFragment_WhenASecondHelloVerifyRequestBringsANewCookie_SendsANewClientHelloAndExpectsTheServerAfterIt()
  {
    using var local = RTCCertificate.GenerateCertificate();
    using var peer = RTCCertificate.GenerateCertificate();
    var handshake = new DtlsClientHandshake(local, peer.Fingerprint);
    var firstFlight = handshake.Start(MaxFragmentLength);
    Assert.NotNull(firstFlight);
    Assert.Equal(DtlsHandshakeType.ClientHello, FirstFragment(firstFlight).Type);
    Assert.Empty(Parse(FirstFragment(firstFlight)).Cookie);

    var firstCookie = new byte[] { 1, 2, 3 };
    var afterFirst = handshake.HandleFragment(VerifyRequest(firstCookie, messageSequence: 0, recordSequence: 0), MaxFragmentLength);
    var second = FirstFragment(afterFirst.Flight);
    Assert.Equal(DtlsHandshakeType.ClientHello, second.Type);
    Assert.Equal((ushort)1, second.MessageSequence);
    Assert.Equal(firstCookie, Parse(second).Cookie);

    // RFC 6347 section 4.2.1 has the client answer a repeated request with a new cookie, and a
    // server that changed its secret sends it at any message_seq.
    var secondCookie = new byte[] { 9, 8, 7 };
    var afterSecond = handshake.HandleFragment(VerifyRequest(secondCookie, messageSequence: 0, recordSequence: 5), MaxFragmentLength);
    var third = FirstFragment(afterSecond.Flight);
    Assert.Equal((ushort)2, third.MessageSequence);
    Assert.Equal(secondCookie, Parse(third).Cookie);

    // The server numbers its ServerHello with the newest ClientHello's message_seq.
    var serverHello = DtlsServerHello.Create(RandomNumberGenerator.GetBytes(DtlsServerHello.RandomLength), extendedMasterSecret: false);
    var step = handshake.HandleFragment(Fragment(DtlsHandshakeType.ServerHello, 2, serverHello.Encode(), 6), MaxFragmentLength);
    Assert.Same(DtlsHandshakeStep.None, step);
    Assert.True(handshake.HandleFragment(Fragment(DtlsHandshakeType.ServerHello, 1, serverHello.Encode(), 7), MaxFragmentLength).ResendLastFlight);
  }

  private static DtlsHandshakeFragment FirstFragment(DtlsFlight? flight)
  {
    Assert.NotNull(flight);
    var record = flight.Records[0];
    Assert.Equal(DtlsContentType.Handshake, record.Type);
    Assert.True(DtlsHandshakeCodec.TryRead(record.Payload, 0, out var fragment, out _));
    return fragment;
  }

  private static DtlsHandshakeFragment Fragment(DtlsHandshakeType type, ushort messageSequence, ReadOnlySpan<byte> body, ulong recordSequence)
  {
    var buffer = new byte[DtlsHandshakeCodec.HeaderLength + body.Length];
    _ = DtlsHandshakeCodec.Encode(buffer, type, messageSequence, 0, body, body.Length);
    Assert.True(DtlsHandshakeCodec.TryRead(buffer, recordSequence, out var fragment, out _));
    return fragment;
  }

  private static DtlsClientHello Parse(DtlsHandshakeFragment fragment)
  {
    Assert.True(DtlsClientHello.TryParse(fragment.Body.Span, out var hello));
    return hello;
  }

  private static DtlsHandshakeFragment VerifyRequest(byte[] cookie, ushort messageSequence, ulong recordSequence)
  {
    return Fragment(DtlsHandshakeType.HelloVerifyRequest, messageSequence, DtlsHelloVerifyRequest.Encode(cookie), recordSequence);
  }
}
