using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ControlR.WebRtc.Sdp;

namespace ControlR.WebRtc.Dtls;

// The client half of the full DTLS 1.2 handshake: flights 1, 3, and 5 of RFC 6347 section 4.2.4,
// then the peer's Finished.
internal sealed class DtlsClientHandshake : DtlsHandshake
{
  private DtlsClientHello? _clientHello;
  private bool _complete;
  private bool _extendedMasterSecret;
  private DtlsEcdhKeyPair? _keyPair;
  private byte[] _masterSecret = [];
  private byte[]? _preMasterSecret;
  private X509Certificate2? _serverCertificate;
  private byte[]? _serverEcdhPoint;
  private ServerMessage _serverMessage;
  private byte[]? _serverRandom;
  private bool _serverRequestedCertificate;

  public DtlsClientHandshake(RTCCertificate localCertificate, SdpFingerprint? remoteFingerprint)
      : base(localCertificate, remoteFingerprint)
  {
  }

  public override bool IsComplete => _complete;

  public override DtlsFlight? Start(int maxFragmentLength)
  {
    _clientHello = DtlsClientHello.Create(RandomNumberGenerator.GetBytes(DtlsClientHello.RandomLength));
    var flight = new DtlsFlight(maxFragmentLength) { ExpectsReply = true };
    Send(flight, DtlsHandshakeType.ClientHello, _clientHello.Encode());
    return flight;
  }

  protected override void ClearRoleSecrets()
  {
    _keyPair?.Dispose();
    _keyPair = null;
    CryptographicOperations.ZeroMemory(_masterSecret);
    _masterSecret = [];
    _preMasterSecret = null;
  }

  protected override DtlsHandshakeStep? HandleUnsequenced(in DtlsHandshakeFragment fragment, int maxFragmentLength)
  {
    // RFC 6347 section 4.2.1 sends a HelloVerifyRequest without state at any message_seq, so a fragmented one arrives through the assembler.
    if (fragment.Type != DtlsHandshakeType.HelloVerifyRequest
        || fragment.FragmentOffset != 0
        || fragment.Body.Length != fragment.Length)
    {
      return null;
    }

    return AnswerCookieRequest(fragment.Body.Span, maxFragmentLength);
  }

  protected override DtlsHandshakeStep ProcessDelivered(DtlsHandshakeMessage message, int maxFragmentLength)
  {
    var body = message.Body.Span;
    switch (message.Type, _serverMessage)
    {
      case (DtlsHandshakeType.HelloVerifyRequest, ServerMessage.ServerHello):
        return AnswerCookieRequest(body, maxFragmentLength) ?? DtlsHandshakeStep.None;
      case (DtlsHandshakeType.ServerHello, ServerMessage.ServerHello):
        LogReceived(message);
        HandleServerHello(body);
        _serverMessage = ServerMessage.Certificate;
        return DtlsHandshakeStep.None;
      case (DtlsHandshakeType.Certificate, ServerMessage.Certificate):
        LogReceived(message);
        if (!DtlsCertificateMessage.TryParse(body, out var certificates) || certificates.Count == 0)
        {
          throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.DecodeError), "The server sent a malformed Certificate message or no certificate.");
        }

        _serverCertificate = VerifyPeerCertificate(certificates[0].Span);
        RemoteCertificate = _serverCertificate;
        _serverMessage = ServerMessage.ServerKeyExchange;
        return DtlsHandshakeStep.None;
      case (DtlsHandshakeType.ServerKeyExchange, ServerMessage.ServerKeyExchange):
        LogReceived(message);
        HandleServerKeyExchange(body);
        _serverMessage = ServerMessage.ServerHelloDone;
        return DtlsHandshakeStep.None;
      case (DtlsHandshakeType.CertificateRequest, ServerMessage.ServerHelloDone):
        LogReceived(message);
        if (!DtlsCertificateRequest.AcceptsEcdsaSha256(body))
        {
          throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.HandshakeFailure), "The server requested no certificate this stack can sign with.");
        }

        _serverRequestedCertificate = true;
        return DtlsHandshakeStep.None;
      case (DtlsHandshakeType.ServerHelloDone, ServerMessage.ServerHelloDone):
        LogReceived(message);
        if (body.Length != 0)
        {
          throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.DecodeError), "The ServerHelloDone carries a body.");
        }

        if (!_serverRequestedCertificate)
        {
          throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.HandshakeFailure), "The server did not request a certificate, and a WebRTC handshake authenticates both peers.");
        }

        var flight = BuildClientFlight(maxFragmentLength);
        _serverMessage = ServerMessage.Finished;
        return new DtlsHandshakeStep(flight);
      case (DtlsHandshakeType.Finished, ServerMessage.Finished):
        VerifyFinished(body);
        LogReceived(message);
        _complete = true;
        ClearSecrets();
        return new DtlsHandshakeStep(isComplete: true);
      default:
        throw Fail(
            new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.UnexpectedMessage),
            $"The server sent {message.Type} while the client awaited {_serverMessage}.");
    }
  }

  private DtlsHandshakeStep? AnswerCookieRequest(ReadOnlySpan<byte> body, int maxFragmentLength)
  {
    if (_clientHello is null
        || _serverMessage != ServerMessage.ServerHello
        || !DtlsHelloVerifyRequest.TryParse(body, out var cookie)
        || cookie.AsSpan().SequenceEqual(_clientHello.Cookie))
    {
      return null;
    }

    // RFC 6347 section 4.2.6 leaves the first ClientHello out of the transcript once the cookie exchange is used.
    Log.Clear();
    _clientHello = _clientHello.WithCookie(cookie);
    var flight = new DtlsFlight(maxFragmentLength) { ExpectsReply = true };

    // The server numbers its ServerHello with this ClientHello's message_seq.
    Inbound.Reset(Send(flight, DtlsHandshakeType.ClientHello, _clientHello.Encode()));
    return new DtlsHandshakeStep(flight);
  }

  private DtlsFlight BuildClientFlight(int maxFragmentLength)
  {
    var clientRandom = _clientHello?.Random ?? throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.InternalError), "The client sent no ClientHello.");
    var serverRandom = _serverRandom ?? throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.InternalError), "The server sent no ServerHello.");
    var serverPoint = _serverEcdhPoint ?? throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.InternalError), "The server sent no key exchange.");

    _keyPair = new DtlsEcdhKeyPair();
    var flight = new DtlsFlight(maxFragmentLength) { ExpectsReply = true };
    Send(flight, DtlsHandshakeType.Certificate, DtlsCertificateMessage.Encode(LocalCertificate.Certificate.RawData));

    try
    {
      _preMasterSecret = _keyPair.DeriveSharedSecret(serverPoint);
    }
    catch (Exception exception) when (exception is FormatException or ArgumentException or CryptographicException)
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.IllegalParameter), "The server key exchange point is not a valid P-256 point.");
    }

    Send(flight, DtlsHandshakeType.ClientKeyExchange, DtlsClientKeyExchange.Encode(_keyPair.ExportPublicPoint()));

    // RFC 7627 section 3 ends the session hash at the ClientKeyExchange, so it is taken before the CertificateVerify joins the transcript.
    _masterSecret = _extendedMasterSecret
        ? DtlsPrf.ExtendedMasterSecret(_preMasterSecret, Log.Sha256())
        : DtlsPrf.MasterSecret(_preMasterSecret, clientRandom, serverRandom);
    CryptographicOperations.ZeroMemory(_preMasterSecret);

    // RFC 5246 section 7.4.8 has the client sign every handshake message sent or received before this one.
    var signature = LocalCertificate.Key.SignData(Log.ToArray(), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    Send(flight, DtlsHandshakeType.CertificateVerify, DtlsCertificateVerify.Encode(DtlsSignatureScheme.EcdsaSecp256r1Sha256, signature));
    Keys = new DtlsConnectionKeys(_masterSecret, clientRandom, serverRandom);
    flight.AddChangeCipherSpec();
    Send(flight, DtlsHandshakeType.Finished, DtlsPrf.ClientFinishedVerifyData(_masterSecret, Log.Sha256()), encrypted: true);
    return flight;
  }

  private void HandleServerHello(ReadOnlySpan<byte> body)
  {
    if (!DtlsServerHello.TryParse(body, out var hello))
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.DecodeError), "The ServerHello is malformed.");
    }

    if (hello.Version != DtlsVersion.Dtls12)
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.ProtocolVersion), $"The server selected DTLS version 0x{hello.Version:X4}, and this stack speaks only 1.2.");
    }

    if (hello.CipherSuite != DtlsCipherSuite.TlsEcdheEcdsaWithAes128GcmSha256)
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.HandshakeFailure), "The server selected a cipher suite this stack does not implement.");
    }

    if (hello.CompressionMethod != 0)
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.IllegalParameter), "The server selected a compression method other than null.");
    }

    // RFC 5746 section 3.6 has a server answer the client's empty renegotiation_info with an empty one.
    if (!DtlsHelloExtensions.TryGet(hello.Extensions, DtlsExtensionType.RenegotiationInfo, out var renegotiation)
        || renegotiation.Data.Length != 1
        || renegotiation.Data.Span[0] != 0)
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.HandshakeFailure), "The ServerHello lacks the empty renegotiation_info extension.");
    }

    _extendedMasterSecret = DtlsHelloExtensions.TryGet(hello.Extensions, DtlsExtensionType.ExtendedMasterSecret, out _);
    _serverRandom = hello.Random;
  }

  private void HandleServerKeyExchange(ReadOnlySpan<byte> body)
  {
    if (!DtlsServerKeyExchange.TryParse(body, out var signedParameters, out var point, out var signature))
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.DecodeError), "The ServerKeyExchange is malformed or names a curve this stack does not implement.");
    }

    // RFC 4492 section 5.4 signs ClientHello.random, ServerHello.random, and the parameters as one buffer.
    var clientRandom = _clientHello?.Random ?? throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.InternalError), "The client sent no ClientHello.");
    var serverRandom = _serverRandom ?? throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.InternalError), "The server sent no ServerHello.");
    var signedData = new byte[(2 * DtlsClientHello.RandomLength) + signedParameters.Length];
    clientRandom.CopyTo(signedData, 0);
    serverRandom.CopyTo(signedData, DtlsClientHello.RandomLength);
    signedParameters.CopyTo(signedData.AsSpan(2 * DtlsClientHello.RandomLength));

    using var publicKey = _serverCertificate?.GetECDsaPublicKey();
    if (publicKey is null || !publicKey.VerifyData(signedData, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.DecryptError), "The server key exchange signature does not verify against the server certificate.");
    }

    _serverEcdhPoint = point.ToArray();
  }

  private void VerifyFinished(ReadOnlySpan<byte> body)
  {
    if (!DtlsFinishedMessage.TryParse(body, out var verifyData))
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.DecodeError), "The server Finished message is malformed.");
    }

    var expected = DtlsPrf.ServerFinishedVerifyData(_masterSecret, Log.Sha256());
    var verified = CryptographicOperations.FixedTimeEquals(verifyData, expected);
    CryptographicOperations.ZeroMemory(expected);
    if (!verified)
    {
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.DecryptError), "The server Finished verify data does not match.");
    }
  }

  private enum ServerMessage
  {
    ServerHello,
    Certificate,
    ServerKeyExchange,
    ServerHelloDone,
    Finished,
  }
}
