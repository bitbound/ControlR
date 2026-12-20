using System.Security.Cryptography;
using ControlR.WebRtc.Dtls;

namespace ControlR.WebRtc.Tests.Dtls;

public class DtlsServerHandshakeTests
{
  private const int MaxFragmentLength = 1100;

  [OptInFact("ControlR_RunWebRtcTests")]
  public void HandleFragment_WhenACookielessClientHelloIsReplayedAfterAcceptance_IsSilentlyDropped()
  {
    using var local = RTCCertificate.GenerateCertificate();
    using var peer = RTCCertificate.GenerateCertificate();
    var handshake = new DtlsServerHandshake(local, peer.Fingerprint);
    var first = DtlsClientHello.Create(RandomNumberGenerator.GetBytes(DtlsClientHello.RandomLength));
    var cookie = CookieOf(handshake, first, messageSequence: 0);
    _ = handshake.HandleFragment(Fragment(DtlsHandshakeType.ClientHello, 1, first.WithCookie(cookie).Encode(), 1), MaxFragmentLength);

    // RFC 6347 section 4.1.2.7 gives no reason to answer an unauthenticated repeat of the hello this
    // server already left the cookie state behind for.
    var replay = handshake.HandleFragment(Fragment(DtlsHandshakeType.ClientHello, 0, first.Encode(), 2), MaxFragmentLength);
    Assert.Null(replay.Flight);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void HandleFragment_WhenTheCookieClientHelloChangesTheSessionId_AsksForTheCookieAgain()
  {
    using var local = RTCCertificate.GenerateCertificate();
    using var peer = RTCCertificate.GenerateCertificate();
    var handshake = new DtlsServerHandshake(local, peer.Fingerprint);
    var first = DtlsClientHello.Create(RandomNumberGenerator.GetBytes(DtlsClientHello.RandomLength));
    _ = handshake.HandleFragment(Fragment(DtlsHandshakeType.ClientHello, 0, first.Encode(), 0), MaxFragmentLength);

    // RFC 6347 section 4.2.1 has the server generate its cookie from the ClientHello's values, session_id among them.
    var cookie = CookieOf(handshake, first, messageSequence: 0);
    var changed = first.WithSessionId([1, 2, 3]).WithCookie(cookie);
    var reply = handshake.HandleFragment(Fragment(DtlsHandshakeType.ClientHello, 1, changed.Encode(), 1), MaxFragmentLength);

    Assert.Equal(DtlsHandshakeType.HelloVerifyRequest, FirstFragment(reply.Flight).Type);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void HandleFragment_WhenTheCookieClientHelloRepeatsTheFirstOnesParameters_SendsTheServerFlightNumberedAfterIt()
  {
    using var local = RTCCertificate.GenerateCertificate();
    using var peer = RTCCertificate.GenerateCertificate();
    using var clientKey = new DtlsEcdhKeyPair();
    var handshake = new DtlsServerHandshake(local, peer.Fingerprint);
    var first = DtlsClientHello.Create(RandomNumberGenerator.GetBytes(DtlsClientHello.RandomLength)).WithSessionId([9]);
    const ushort HelloSequence = 4;
    const ulong HelloRecordSequence = 7;

    // The cookie-less hello carries message_seq 3. The one that returns with the cookie is a new message.
    var cookie = CookieOf(handshake, first, messageSequence: (ushort)(HelloSequence - 1));
    var step = handshake.HandleFragment(Fragment(DtlsHandshakeType.ClientHello, HelloSequence, first.WithCookie(cookie).Encode(), HelloRecordSequence), MaxFragmentLength);

    // RFC 6347 sections 4.2.1 and 4.2.2 number the server's first message and record after the ClientHello.
    var flight = step.Flight;
    Assert.NotNull(flight);
    Assert.Equal(HelloRecordSequence, flight.FirstRecordSequence);
    Assert.Equal(DtlsHandshakeType.ServerHello, FirstFragment(flight).Type);
    Assert.Equal(HelloSequence, FirstFragment(flight).MessageSequence);

    // The client's own messages then count from the next message_seq.
    var certificate = DtlsCertificateMessage.Encode(peer.Certificate.RawData);
    _ = handshake.HandleFragment(Fragment(DtlsHandshakeType.Certificate, (ushort)(HelloSequence + 1), certificate, 8), MaxFragmentLength);
    var keyExchange = DtlsClientKeyExchange.Encode(clientKey.ExportPublicPoint());
    _ = handshake.HandleFragment(Fragment(DtlsHandshakeType.ClientKeyExchange, (ushort)(HelloSequence + 2), keyExchange, 9), MaxFragmentLength);
    Assert.NotNull(handshake.Keys);
  }


  private static byte[] CookieOf(DtlsServerHandshake handshake, DtlsClientHello hello, ushort messageSequence)
  {
    var reply = handshake.HandleFragment(Fragment(DtlsHandshakeType.ClientHello, messageSequence, hello.Encode(), 0), MaxFragmentLength);
    var request = FirstFragment(reply.Flight);
    Assert.Equal(DtlsHandshakeType.HelloVerifyRequest, request.Type);
    Assert.True(DtlsHelloVerifyRequest.TryParse(request.Body.Span, out var cookie));
    return cookie;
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
}
