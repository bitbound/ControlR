using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ControlR.WebRtc.Sdp;

namespace ControlR.WebRtc.Dtls;

// The server half of the full DTLS 1.2 handshake: the stateless cookie reply of RFC 6347
// section 4.2.1, flight 4 of section 4.2.4, then the final flight of ChangeCipherSpec and Finished.
internal sealed class DtlsServerHandshake : DtlsHandshake
{
  private const int CookieLength = 20;

  private readonly byte[] _cookieSecret = RandomNumberGenerator.GetBytes(32);

  private X509Certificate2? _clientCertificate;
  private ClientMessage _clientMessage;
  private byte[]? _clientRandom;
  private bool _complete;
  private bool _extendedMasterSecret;
  private DtlsEcdhKeyPair? _keyPair;
  private byte[] _masterSecret = [];
  private byte[]? _preMasterSecret;
  private byte[]? _serverRandom;

  public DtlsServerHandshake(RTCCertificate localCertificate, SdpFingerprint? remoteFingerprint)
      : base(localCertificate, remoteFingerprint)
  {
  }

  public override bool IsComplete => _complete;

  public override DtlsFlight? Start(int maxFragmentLength)
  {
    return null;
  }

  protected override void ClearRoleSecrets()
  {
    _keyPair?.Dispose();
    _keyPair = null;
    CryptographicOperations.ZeroMemory(_cookieSecret);
    CryptographicOperations.ZeroMemory(_masterSecret);
    _masterSecret = [];
    _preMasterSecret = null;
  }

  protected override DtlsHandshakeStep? HandleUnsequenced(in DtlsHandshakeFragment fragment, int maxFragmentLength)
  {
    // RFC 6347 section 4.2.1 answers a ClientHello before any state exists, so a spoofed one costs no work.
    if (fragment.Type != DtlsHandshakeType.ClientHello || fragment.FragmentOffset != 0 || fragment.Body.Length != fragment.Length)
    {
      return null;
    }

    // A ClientHello with a valid cookie goes through the assembler, which tells a retransmission from a new one.
    if (DtlsClientHello.TryParse(fragment.Body.Span, out var hello) && HasValidCookie(hello))
    {
      return null;
    }

    // After the ClientHello is accepted, a replayed cookie-less one is an unauthenticated repeat of
    // a message this server already answered. RFC 6347 section 4.1.2.7 gives no reason to answer it,
    // and each answer would hand the sender another HelloVerifyRequest flight for free.
    return _clientMessage == ClientMessage.ClientHello
        ? BuildCookieReply(fragment.Body.Span, fragment.MessageSequence, fragment.RecordSequence, maxFragmentLength)
        : DtlsHandshakeStep.None;
  }

  protected override DtlsHandshakeStep ProcessDelivered(DtlsHandshakeMessage message, int maxFragmentLength)
  {
    var body = message.Body.Span;
    switch (message.Type, _clientMessage)
    {
      case (DtlsHandshakeType.ClientHello, ClientMessage.ClientHello):
        // A fragmented first ClientHello reaches here too, and still needs the cookie reply.
        return DtlsClientHello.TryParse(body, out var hello) && HasValidCookie(hello)
            ? StartServerFlight(message.Body, message.MessageSequence, message.RecordSequence, maxFragmentLength)
            : BuildCookieReply(body, message.MessageSequence, message.RecordSequence, maxFragmentLength);
      case (DtlsHandshakeType.Certificate, ClientMessage.Certificate):
        LogReceived(message);
        if (!DtlsCertificateMessage.TryParse(body, out var certificates) || certificates.Count == 0)
        {
          throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.HandshakeFailure), "The client sent no certificate, and a WebRTC handshake authenticates both peers.");
        }

        _clientCertificate = VerifyPeerCertificate(certificates[0].Span);
        RemoteCertificate = _clientCertificate;
        _clientMessage = ClientMessage.ClientKeyExchange;
        return DtlsHandshakeStep.None;
      case (DtlsHandshakeType.ClientKeyExchange, ClientMessage.ClientKeyExchange):
        return HandleClientKeyExchange(message);
      case (DtlsHandshakeType.CertificateVerify, ClientMessage.CertificateVerify):
        return HandleCertificateVerify(message);
      case (DtlsHandshakeType.Finished, ClientMessage.Finished):
        return HandleClientFinished(message, maxFragmentLength);
      default:
        throw Fail(
            new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.UnexpectedMessage),
            $"The client sent {message.Type} while the server awaited {_clientMessage}.");
    }
  }

  private DtlsHandshakeStep BuildCookieReply(ReadOnlySpan<byte> body, ushort messageSequence, ulong recordSequence, int maxFragmentLength)
  {
    // RFC 6347 section 4.1.2.7 advises against alerting on malformed records, so an unparsable ClientHello is dropped.
    if (!DtlsClientHello.TryParse(body, out var hello))
    {
      return DtlsHandshakeStep.None;
    }

    var flight = new DtlsFlight(maxFragmentLength) { FirstRecordSequence = recordSequence };

    // The reply joins no transcript and always takes message_seq 0, since the server keeps no state.
    flight.AddHandshakeMessage(DtlsHandshakeType.HelloVerifyRequest, 0, DtlsHelloVerifyRequest.Encode(ComputeCookie(hello)), encrypted: false);

    // RFC 6347 section 4.2.2 gives the ClientHello that returns with the cookie the next message_seq.
    if (_clientMessage == ClientMessage.ClientHello)
    {
      Inbound.Reset(checked((ushort)(messageSequence + 1)));
    }

    return new DtlsHandshakeStep(flight);
  }

  private byte[] BuildServerKeyExchange()
  {
    var keyPair = _keyPair ?? throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.InternalError), "The server generated no ephemeral key.");
    var point = keyPair.ExportPublicPoint();

    var parameters = new byte[point.Length + 4];
    var writer = new DtlsByteWriter(parameters);
    writer.WriteByte(DtlsEc.NamedCurveType);
    writer.WriteUInt16(DtlsEc.Secp256r1);
    writer.WriteVector8(point);

    // RFC 4492 section 5.4 has the server sign ClientHello.random, ServerHello.random, and ServerECDHParams.
    var signedData = new byte[parameters.Length + (2 * DtlsClientHello.RandomLength)];
    _clientRandom?.CopyTo(signedData, 0);
    _serverRandom?.CopyTo(signedData, DtlsClientHello.RandomLength);
    parameters.CopyTo(signedData, 2 * DtlsClientHello.RandomLength);
    var signature = LocalCertificate.Key.SignData(signedData, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    return DtlsServerKeyExchange.Encode(point, signature);
  }

  private byte[] ComputeCookie(DtlsClientHello hello)
  {
    // RFC 6347 section 4.2.1 defines the cookie as HMAC over the client's parameters, hashed here over the ClientHello with no cookie.
    using var hmac = new HMACSHA256(_cookieSecret);
    return hmac.ComputeHash(hello.WithCookie([]).Encode()).AsSpan(0, CookieLength).ToArray();
  }

  private DtlsHandshakeStep HandleCertificateVerify(DtlsHandshakeMessage message)
  {
    if (!DtlsCertificateVerify.TryParse(message.Body.Span, out var scheme, out var signature) || scheme != DtlsSignatureScheme.EcdsaSecp256r1Sha256)
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.IllegalParameter), "The CertificateVerify names a signature scheme this stack does not accept.");
    }

    // RFC 5246 section 7.4.8 has the signature cover the transcript up to, but not including, this message.
    using var publicKey = _clientCertificate?.GetECDsaPublicKey();
    if (publicKey is null || !publicKey.VerifyData(Log.ToArray(), signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.DecryptError), "The client CertificateVerify signature does not verify against the client certificate.");
    }

    LogReceived(message);
    _clientMessage = ClientMessage.Finished;
    return DtlsHandshakeStep.None;
  }

  private DtlsHandshakeStep HandleClientFinished(DtlsHandshakeMessage message, int maxFragmentLength)
  {
    if (!DtlsFinishedMessage.TryParse(message.Body.Span, out var verifyData))
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.DecryptError), "The client Finished message is malformed.");
    }

    var expected = DtlsPrf.ClientFinishedVerifyData(_masterSecret, Log.Sha256());
    var verified = CryptographicOperations.FixedTimeEquals(verifyData, expected);
    CryptographicOperations.ZeroMemory(expected);
    if (!verified)
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.DecryptError), "The client Finished verify data does not match.");
    }

    LogReceived(message);
    var flight = new DtlsFlight(maxFragmentLength);
    flight.AddChangeCipherSpec();
    Send(flight, DtlsHandshakeType.Finished, DtlsPrf.ServerFinishedVerifyData(_masterSecret, Log.Sha256()), encrypted: true);
    _complete = true;
    ClearSecrets();
    return new DtlsHandshakeStep(flight, isComplete: true);
  }

  private DtlsHandshakeStep HandleClientKeyExchange(DtlsHandshakeMessage message)
  {
    if (!DtlsClientKeyExchange.TryParse(message.Body.Span, out var point))
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.DecodeError), "The ClientKeyExchange is malformed.");
    }

    LogReceived(message);
    var keyPair = _keyPair ?? throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.InternalError), "The server generated no ephemeral key.");
    try
    {
      _preMasterSecret = keyPair.DeriveSharedSecret(point);
    }
    catch (Exception exception) when (exception is FormatException or ArgumentException or CryptographicException)
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.IllegalParameter), "The client key exchange point is not a valid P-256 point.");
    }

    var clientRandom = _clientRandom ?? throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.InternalError), "The client sent no ClientHello.");
    var serverRandom = _serverRandom ?? throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.InternalError), "The server generated no ServerHello.");

    // RFC 7627 section 3 ends the session hash at the ClientKeyExchange, which is now in the transcript.
    _masterSecret = _extendedMasterSecret
        ? DtlsPrf.ExtendedMasterSecret(_preMasterSecret, Log.Sha256())
        : DtlsPrf.MasterSecret(_preMasterSecret, clientRandom, serverRandom);
    CryptographicOperations.ZeroMemory(_preMasterSecret);
    Keys = new DtlsConnectionKeys(_masterSecret, clientRandom, serverRandom);
    _clientMessage = ClientMessage.CertificateVerify;
    return DtlsHandshakeStep.None;
  }

  private bool HasValidCookie(DtlsClientHello hello)
  {
    return hello.Cookie.Length == CookieLength
        && CryptographicOperations.FixedTimeEquals(hello.Cookie, ComputeCookie(hello));
  }

  private DtlsHandshakeStep StartServerFlight(ReadOnlyMemory<byte> body, ushort messageSequence, ulong recordSequence, int maxFragmentLength)
  {
    // The unsequenced path already answered a ClientHello without a valid cookie.
    if (!DtlsClientHello.TryParse(body.Span, out var hello) || !HasValidCookie(hello))
    {
      return DtlsHandshakeStep.None;
    }

    if (hello.Version != DtlsVersion.Dtls12)
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.ProtocolVersion), $"The client offered DTLS version 0x{hello.Version:X4}, and this stack speaks only 1.2.");
    }

    if (!hello.CipherSuites.Contains((ushort)DtlsCipherSuite.TlsEcdheEcdsaWithAes128GcmSha256))
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.HandshakeFailure), "The client offered no cipher suite this stack implements.");
    }

    if (!hello.CompressionMethods.Contains((byte)0))
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.HandshakeFailure), "The client offered no null compression method.");
    }

    if (!DtlsHelloExtensions.ListsUInt16(hello.Extensions, DtlsExtensionType.SupportedGroups, DtlsEc.Secp256r1)
        || !DtlsHelloExtensions.ListsUInt8(hello.Extensions, DtlsExtensionType.EcPointFormats, 0)
        || !DtlsHelloExtensions.ListsScheme(hello.Extensions, DtlsSignatureScheme.EcdsaSecp256r1Sha256))
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.HandshakeFailure), "The client does not offer the P-256 curve, uncompressed points, and ecdsa_secp256r1_sha256.");
    }

    LogReceived(DtlsHandshakeType.ClientHello, messageSequence, body.Span);
    _clientRandom = hello.Random;
    _serverRandom = RandomNumberGenerator.GetBytes(DtlsServerHello.RandomLength);
    _extendedMasterSecret = DtlsHelloExtensions.TryGet(hello.Extensions, DtlsExtensionType.ExtendedMasterSecret, out _);
    _keyPair = new DtlsEcdhKeyPair();

    // RFC 6347 sections 4.2.1 and 4.2.2 have the first reply reuse the ClientHello's message_seq and record sequence number.
    NextSendSequence = messageSequence;
    var flight = new DtlsFlight(maxFragmentLength) { ExpectsReply = true, FirstRecordSequence = recordSequence };
    Send(flight, DtlsHandshakeType.ServerHello, DtlsServerHello.Create(_serverRandom, _extendedMasterSecret).Encode());
    Send(flight, DtlsHandshakeType.Certificate, DtlsCertificateMessage.Encode(LocalCertificate.Certificate.RawData));
    Send(flight, DtlsHandshakeType.ServerKeyExchange, BuildServerKeyExchange());
    Send(flight, DtlsHandshakeType.CertificateRequest, DtlsCertificateRequest.Encode());
    Send(flight, DtlsHandshakeType.ServerHelloDone, ReadOnlyMemory<byte>.Empty);
    _clientMessage = ClientMessage.Certificate;
    return new DtlsHandshakeStep(flight);
  }

  private enum ClientMessage
  {
    ClientHello,
    Certificate,
    ClientKeyExchange,
    CertificateVerify,
    Finished,
  }
}
