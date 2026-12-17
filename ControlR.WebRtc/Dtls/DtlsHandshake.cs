using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ControlR.WebRtc.Sdp;

namespace ControlR.WebRtc.Dtls;

// What both handshake roles share: the message_seq receive rules of RFC 6347 section 4.2.2,
// the transcript hash input, and the binding of the peer certificate to the SDP fingerprint.
internal abstract class DtlsHandshake
{
  private const string Sha256 = "sha-256";

  private int _deliveredCount;

  protected DtlsHandshake(RTCCertificate localCertificate, SdpFingerprint? remoteFingerprint)
  {
    LocalCertificate = localCertificate;
    RemoteFingerprint = remoteFingerprint;
  }

  // Rises whenever a whole new message arrives, which lets the transport tell progress from a retransmission.
  public int DeliveredCount => _deliveredCount;
  public abstract bool IsComplete { get; }
  public DtlsConnectionKeys? Keys { get; protected set; }
  public X509Certificate2? RemoteCertificate { get; protected set; }

  protected DtlsMessageAssembler Inbound { get; } = new();
  protected RTCCertificate LocalCertificate { get; }
  protected DtlsHandshakeLog Log { get; } = new();
  protected ushort NextSendSequence { get; set; }
  protected SdpFingerprint? RemoteFingerprint { get; }

  public DtlsHandshakeStep HandleFragment(in DtlsHandshakeFragment fragment, int maxFragmentLength)
  {
    if (fragment.Type == DtlsHandshakeType.HelloRequest)
    {
      // RFC 5246 section 7.4.1.1 has a client ignore the message mid-handshake, and RFC 8827 section 6.5 rejects the renegotiation once complete.
      return IsComplete
          ? new DtlsHandshakeStep(alert: DtlsAlert.NoRenegotiation)
          : DtlsHandshakeStep.None;
    }

    var unsequenced = HandleUnsequenced(fragment, maxFragmentLength);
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
          _deliveredCount++;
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

  protected abstract DtlsHandshakeStep? HandleUnsequenced(in DtlsHandshakeFragment fragment, int maxFragmentLength);

  protected void LogReceived(DtlsHandshakeMessage message)
  {
    Log.Append(message);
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

    var parsed = X509CertificateLoader.LoadCertificate(certificate);

    // RFC 8122 section 5 makes the fingerprint the hash of the DER-encoded certificate.
    if (!SHA256.HashData(parsed.RawData).AsSpan().SequenceEqual(RemoteFingerprint.Digest))
    {
      throw Fail(
          new DtlsAlert(DtlsAlertLevel.Fatal, DtlsAlertDescription.BadCertificate),
          "The peer certificate does not match the fingerprint received in SDP.");
    }

    return parsed;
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
