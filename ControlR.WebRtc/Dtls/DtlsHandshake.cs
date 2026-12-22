using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ControlR.WebRtc.Sdp;

namespace ControlR.WebRtc.Dtls;

// What both handshake roles share: the message_seq receive rules of RFC 6347 section 4.2.2,
// the transcript hash input, and the binding of the peer certificate to the SDP fingerprint.
internal abstract class DtlsHandshake
{
  private const string Sha256 = "sha-256";

  protected DtlsHandshake(RTCCertificate localCertificate, SdpFingerprint? remoteFingerprint)
  {
    LocalCertificate = localCertificate;
    RemoteFingerprint = remoteFingerprint;
  }

  public abstract bool IsComplete { get; }
  public DtlsConnectionKeys? Keys { get; protected set; }
  public X509Certificate2? RemoteCertificate { get; protected set; }

  protected DtlsMessageAssembler Inbound { get; } = new();
  protected RTCCertificate LocalCertificate { get; }
  protected DtlsHandshakeLog Log { get; } = new();
  protected ushort NextSendSequence { get; set; }
  protected SdpFingerprint? RemoteFingerprint { get; }

  // Releases the ephemeral key material and secrets the role holds. Every terminal path calls
  // it, and the success path already has, so it stays idempotent.
  public void ClearSecrets()
  {
    ClearRoleSecrets();
  }

  public DtlsHandshakeStep HandleFragment(in DtlsHandshakeFragment fragment, int maxFragmentLength)
  {
    if (fragment.Type == DtlsHandshakeType.HelloRequest)
    {
      // This stack does not renegotiate, and RFC 6347 section 4.1.2.7 advises against answering unauthenticated records.
      return DtlsHandshakeStep.None;
    }

    // A completed handshake answers no stateless path, which would only reply to unauthenticated records.
    var unsequenced = IsComplete ? null : HandleUnsequenced(fragment, maxFragmentLength);
    if (unsequenced is not null)
    {
      return unsequenced;
    }

    switch (Inbound.Add(fragment))
    {
      case DtlsAssemblyResult.Duplicate:
        return new DtlsHandshakeStep(resendLastFlight: true);
      case DtlsAssemblyResult.Delivered:
        var step = DtlsHandshakeStep.None;
        while (Inbound.TryTakeReady(out var message))
        {
          if (IsComplete)
          {
            // Consume the sequence; a post-completion message is not from the authenticated peer.
            continue;
          }

          step = Merge(step, ProcessDelivered(message, maxFragmentLength));
        }

        return step;
      default:
        return DtlsHandshakeStep.None;
    }
  }

  public abstract DtlsFlight? Start(int maxFragmentLength);

  protected static DtlsHandshakeException Fail(DtlsAlert alert, string message)
  {
    return new DtlsHandshakeException(alert, message);
  }

  protected virtual void ClearRoleSecrets()
  {
  }

  protected abstract DtlsHandshakeStep? HandleUnsequenced(in DtlsHandshakeFragment fragment, int maxFragmentLength);

  protected void LogReceived(DtlsHandshakeMessage message)
  {
    Log.Append(message);
  }

  protected void LogReceived(DtlsHandshakeType type, ushort messageSequence, ReadOnlySpan<byte> body)
  {
    Log.Append(type, messageSequence, body);
  }

  protected abstract DtlsHandshakeStep ProcessDelivered(DtlsHandshakeMessage message, int maxFragmentLength);

  // Assigns the next message_seq, adds the message to the flight, and enters it in the transcript.
  protected ushort Send(DtlsFlight flight, DtlsHandshakeType type, ReadOnlyMemory<byte> body, bool encrypted = false)
  {
    var sequence = NextSendSequence++;
    flight.AddHandshakeMessage(type, sequence, body, encrypted);
    Log.Append(type, sequence, body.Span);
    return sequence;
  }

  protected X509Certificate2 VerifyPeerCertificate(ReadOnlySpan<byte> certificate)
  {
    if (RemoteFingerprint is null)
    {
      throw Fail(
          new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.HandshakeFailure),
          "No remote fingerprint was signaled, so the peer certificate cannot be verified.");
    }

    if (RemoteFingerprint.Algorithm != Sha256)
    {
      throw Fail(
          new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.UnsupportedCertificate),
          $"The remote fingerprint uses {RemoteFingerprint.Algorithm}, and this stack verifies only sha-256.");
    }

    var parsed = LoadPeerCertificate(certificate);

    // RFC 8122 section 5 makes the fingerprint the hash of the DER-encoded certificate.
    if (!SHA256.HashData(parsed.RawData).AsSpan().SequenceEqual(RemoteFingerprint.Digest))
    {
      parsed.Dispose();
      throw Fail(
          new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.BadCertificate),
          "The peer certificate does not match the fingerprint received in SDP.");
    }

    return parsed;
  }

  private static X509Certificate2 LoadPeerCertificate(ReadOnlySpan<byte> certificate)
  {
    try
    {
      return X509CertificateLoader.LoadCertificate(certificate);
    }
    catch (Exception exception) when (exception is FormatException or ArgumentException or CryptographicException)
    {
      // Malformed peer DER must surface as a DTLS alert, not as a generic processing failure.
      throw Fail(new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.DecodeError), "The peer certificate could not be parsed.");
    }
  }

  private static DtlsHandshakeStep Merge(DtlsHandshakeStep earlier, DtlsHandshakeStep later)
  {
    if (ReferenceEquals(earlier, DtlsHandshakeStep.None))
    {
      return later;
    }

    return new DtlsHandshakeStep(
        later.Flight ?? earlier.Flight,
        later.ResendLastFlight || earlier.ResendLastFlight,
        later.IsComplete || earlier.IsComplete,
        later.Alert ?? earlier.Alert);
  }
}
