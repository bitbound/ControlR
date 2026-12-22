namespace ControlR.WebRtc.Dtls;

// Rejects an exact repeat of a recently seen sequence number without keeping a window edge.
// RFC 6347 section 4.1.2.6 advances its window only once a record is validated, and no epoch 0 record ever is.
// An edge would let one forged datagram with a high sequence number shut out every real record after it.
internal sealed class DtlsSeenRecords
{
  // The window width RFC 6347 section 4.1.2.6 prefers.
  private const int Capacity = 64;

  private readonly Queue<ulong> _order = new();
  private readonly HashSet<ulong> _seen = [];

  public void Add(ulong sequence)
  {
    if (!_seen.Add(sequence))
    {
      return;
    }

    _order.Enqueue(sequence);
    while (_order.Count > Capacity)
    {
      _seen.Remove(_order.Dequeue());
    }
  }

  public bool IsNew(ulong sequence)
  {
    return !_seen.Contains(sequence);
  }
}
