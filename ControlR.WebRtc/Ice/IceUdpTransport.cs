using System.Net;
using System.Net.Sockets;
using ControlR.WebRtc.Dtls;
using ControlR.WebRtc.Stun;

namespace ControlR.WebRtc.Ice;

// A UDP socket bound to a local endpoint that pumps every received datagram through one
// StunClient and hands the leftover requests and indications to its owner.
public sealed class IceUdpTransport : IIceTransport
{
  private readonly CancellationTokenSource _closed = new();
  private readonly UdpClient _udp;

  private int _disposed;
  private Task? _receiveLoop;

  public IceUdpTransport(IPEndPoint localEndpoint)
  {
    ArgumentNullException.ThrowIfNull(localEndpoint);
    _udp = new UdpClient(localEndpoint.AddressFamily);
    _udp.Client.Bind(localEndpoint);
    LocalEndPoint = (IPEndPoint)_udp.Client.LocalEndPoint!;
    Client = new StunClient();
  }

  // Fires for datagrams whose first byte falls in the DTLS range of RFC 7983 section 7. STUN
  // never reaches this event.
  public event Action<ReadOnlyMemory<byte>, IPEndPoint>? DtlsDatagramReceived;

  // Fires for STUN requests and indications the transport received and no client transaction consumed.
  public event Action<StunMessage, IPEndPoint>? RequestReceived;

  public StunClient Client { get; }
  public IPEndPoint LocalEndPoint { get; }

  // When set, inbound requests are parsed with this password and only authenticated requests
  // reach the RequestReceived event. Connectivity checks carry MESSAGE-INTEGRITY computed with
  // the receiving agent's own password, which is the short-term credential mechanism of
  // RFC 8445 section 7.3.
  public string? RequestVerificationPassword { get; set; }

  public void CancelRequest(ReadOnlySpan<byte> transactionId)
  {
    Client.CancelTransaction(transactionId);
  }

  public async ValueTask DisposeAsync()
  {
    if (Interlocked.Exchange(ref _disposed, 1) != 0)
    {
      return;
    }

    _closed.Cancel();
    _udp.Dispose();
    if (_receiveLoop is not null)
    {
      await _receiveLoop.ConfigureAwait(false);
    }

    _closed.Dispose();
  }

  public void Send(StunMessage message, IPEndPoint remote)
  {
    ArgumentNullException.ThrowIfNull(message);
    ArgumentNullException.ThrowIfNull(remote);
    _udp.Send(message.Write(), remote);
  }

  public void Send(byte[] datagram, IPEndPoint remote)
  {
    ArgumentNullException.ThrowIfNull(datagram);
    ArgumentNullException.ThrowIfNull(remote);
    _udp.Send(datagram, remote);
  }

  public void Send(ReadOnlySpan<byte> datagram, IPEndPoint remote)
  {
    ArgumentNullException.ThrowIfNull(remote);
    _udp.Send(datagram, remote);
  }

  public Task<StunMessage?> SendRequestAsync(StunMessage request, string? password, IPEndPoint remote, CancellationToken cancellationToken)
  {
    ArgumentNullException.ThrowIfNull(remote);
    return Client.RequestAsync(request, password, (datagram, token) => _udp.SendAsync(datagram, remote, token).AsTask(), cancellationToken, remote);
  }

  public void SendSigned(StunMessage message, string password, StunIntegrityAlgorithm algorithm, IPEndPoint remote)
  {
    ArgumentNullException.ThrowIfNull(message);
    ArgumentNullException.ThrowIfNull(password);
    ArgumentNullException.ThrowIfNull(remote);
    _udp.Send(message.WriteSigned(password, algorithm), remote);
  }

  public void Start()
  {
    _receiveLoop ??= ReceiveLoopAsync(_closed.Token);
  }

  private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
  {
    try
    {
      while (true)
      {
        cancellationToken.ThrowIfCancellationRequested();
        UdpReceiveResult received;
        try
        {
          received = await _udp.ReceiveAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException) when (_disposed == 0 && !cancellationToken.IsCancellationRequested)
        {
          // Windows raises WSAECONNRESET on the next receive after a send drew an ICMP
          // port-unreachable from a closed peer port, which is routine during connectivity
          // checks. The socket stays usable, so the loop keeps pumping instead of going deaf.
          continue;
        }

        if (DtlsRecordCodec.IsDtlsDatagram(received.Buffer.AsSpan()))
        {
          try
          {
            DtlsDatagramReceived?.Invoke(received.Buffer, received.RemoteEndPoint);
          }
          catch (Exception)
          {
            // A faulty subscriber must not leave the socket deaf for the rest of the session.
          }

          continue;
        }

        if (Client.TryHandleResponse(received.Buffer, received.RemoteEndPoint))
        {
          continue;
        }

        var verificationPassword = RequestVerificationPassword;
        if (StunMessage.TryParse(received.Buffer, verificationPassword, verificationPassword is not null, out var message, out _)
            && (message.IsRequest || message.IsIndication))
        {
          try
          {
            RequestReceived?.Invoke(message, received.RemoteEndPoint);
          }
          catch (Exception)
          {
            // A faulty subscriber must not leave the socket deaf for the rest of the session.
          }
        }
      }
    }
    catch (OperationCanceledException)
    {
    }
    catch (ObjectDisposedException)
    {
    }
    catch (SocketException)
    {
      // Closing the socket while a receive is in flight surfaces as a socket error on some
      // platforms, and it means the transport is shutting down.
    }
  }
}
