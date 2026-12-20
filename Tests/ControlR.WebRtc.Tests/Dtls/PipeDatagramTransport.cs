using System.Collections.Concurrent;
using System.Threading.Channels;
using ControlR.WebRtc.Dtls;

namespace ControlR.WebRtc.Tests.Dtls;

// An in-memory datagram channel with one ordered queue per direction, so a test can drop,
// inspect, or replay datagrams without a socket.
internal sealed class PipeDatagramTransport : IDtlsDatagramTransport
{
  private readonly Channel<byte[]> _inbound = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });

  private PipeDatagramTransport _peer = null!;

  private PipeDatagramTransport()
  {
    _ = PumpAsync();
  }

  public event Action<ReadOnlyMemory<byte>>? DatagramReceived;

  // Returns true to drop the datagram instead of queueing it for the peer. The array is the
  // copy that will be queued, so a test may alter it in place.
  public Func<byte[], bool>? Drop { get; set; }

  // How many datagrams the Drop predicate discarded.
  public int Dropped { get; private set; }

  // Every datagram handed to Send, in order, whether or not it was dropped.
  public ConcurrentQueue<byte[]> Sent { get; } = new();

  public static (PipeDatagramTransport Left, PipeDatagramTransport Right) CreatePair()
  {
    var left = new PipeDatagramTransport();
    var right = new PipeDatagramTransport();
    left._peer = right;
    right._peer = left;
    return (left, right);
  }

  public void Dispose()
  {
    _inbound.Writer.TryComplete();
  }

  // Queues a datagram as if it had just arrived from the peer, as a replayed record would.
  public void Inject(ReadOnlySpan<byte> datagram)
  {
    _inbound.Writer.TryWrite(datagram.ToArray());
  }

  public void Send(ReadOnlySpan<byte> datagram)
  {
    var copy = datagram.ToArray();
    Sent.Enqueue(copy);
    if (Drop?.Invoke(copy) == true)
    {
      Dropped++;
      return;
    }

    _peer._inbound.Writer.TryWrite(copy);
  }

  private async Task PumpAsync()
  {
    await foreach (var datagram in _inbound.Reader.ReadAllAsync().ConfigureAwait(false))
    {
      DatagramReceived?.Invoke(datagram);
    }
  }
}
