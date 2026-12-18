using System.Net;
using ControlR.WebRtc.Stun;

namespace ControlR.WebRtc.Ice;

// The path behind one local candidate. Every member is addressed to the peer. A host candidate
// sends straight to it, and a relayed candidate sends through its TURN allocation.
public interface IIceTransport : IAsyncDisposable
{
  event Action<ReadOnlyMemory<byte>, IPEndPoint>? DtlsDatagramReceived;

  event Action<StunMessage, IPEndPoint>? RequestReceived;

  // When set, inbound requests are parsed with this password and only authenticated requests
  // reach RequestReceived, the short-term credential mechanism of RFC 8445 section 7.3.
  string? RequestVerificationPassword { get; set; }

  void CancelRequest(ReadOnlySpan<byte> transactionId);

  void Send(ReadOnlySpan<byte> datagram, IPEndPoint remote);

  // Null means the peer did not answer or the path to it could not be opened.
  Task<StunMessage?> SendRequestAsync(StunMessage request, string? password, IPEndPoint remote, CancellationToken cancellationToken);

  void SendSigned(StunMessage message, string password, StunIntegrityAlgorithm algorithm, IPEndPoint remote);
}
