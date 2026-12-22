namespace ControlR.WebRtc.Sctp;

// The received TSN bookkeeping behind the SACK chunk of RFC 9260 section 3.3.4. The offsets hold
// the TSNs above the cumulative point, so the gap blocks are offsets as the chunk defines them.
internal sealed class SctpReceiveWindow
{
  private const int MaximumDuplicateTsns = 32;

  private readonly List<uint> _duplicateTsns = [];
  private readonly int _maximumOutOfOrderChunks;
  private readonly List<uint> _offsets = [];

  public SctpReceiveWindow(uint peerInitialTsn, int maximumOutOfOrderChunks)
  {
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumOutOfOrderChunks);

    // RFC 9260 section 3.3.4 sets the cumulative point to the peer's initial TSN minus one while
    // no DATA chunk has arrived.
    CumulativeTsnAck = unchecked(peerInitialTsn - 1);
    _maximumOutOfOrderChunks = maximumOutOfOrderChunks;
  }

  public uint CumulativeTsnAck { get; private set; }

  public IReadOnlyList<uint> DuplicateTsns => _duplicateTsns;

  public void AddDuplicate(uint tsn)
  {
    if (_duplicateTsns.Count < MaximumDuplicateTsns)
    {
      _duplicateTsns.Add(tsn);
    }
  }

  // RFC 3758 section 3.6 moves the cumulative point to the value a FORWARD TSN carried and drops
  // the offsets it covers, because the sender will never send those TSNs.
  public void AdvanceTo(uint tsn)
  {
    if (SctpTsn.IsLessOrEqual(tsn, CumulativeTsnAck))
    {
      return;
    }

    var delta = unchecked(tsn - CumulativeTsnAck);
    CumulativeTsnAck = tsn;
    _offsets.RemoveAll(offset => offset <= delta);
    for (var index = 0; index < _offsets.Count; index++)
    {
      _offsets[index] = unchecked(_offsets[index] - delta);
    }

    Absorb();
  }

  // Whether the window can hold one more out of order TSN. The next expected TSN takes no slot.
  public bool CanRecord(uint tsn)
  {
    if (tsn == SctpTsn.Add(CumulativeTsnAck, 1))
    {
      return true;
    }

    // A TSN serially farther ahead than the buffer holds chunks is outside what flow control can
    // produce, and recording one would occupy a slot no acknowledgement can free. The gap blocks of
    // RFC 9260 section 3.3.4 carry sixteen-bit offsets, so a TSN past the widest one could never be
    // acknowledged either.
    var offset = unchecked(tsn - CumulativeTsnAck);
    return offset <= Math.Min((uint)_maximumOutOfOrderChunks, ushort.MaxValue) && _offsets.Count < _maximumOutOfOrderChunks;
  }

  public void ClearDuplicates()
  {
    _duplicateTsns.Clear();
  }

  // RFC 9260 section 6.7 reports the blocks from the lowest TSN up and leaves the rest
  // unacknowledged when they do not all fit.
  public IReadOnlyList<SctpGapAckBlock> GetGapAckBlocks(int maximumBlocks)
  {
    var blocks = new List<SctpGapAckBlock>();
    var index = 0;
    while (index < _offsets.Count && blocks.Count < maximumBlocks)
    {
      var start = _offsets[index];
      if (start > ushort.MaxValue)
      {
        break;
      }

      var end = start;

      // RFC 9260 section 3.3.4 gives the end offset sixteen bits, so a run stops at the widest
      // offset the field can hold and the TSNs above it stay unacknowledged.
      while (index + 1 < _offsets.Count && _offsets[index + 1] == end + 1 && end < ushort.MaxValue)
      {
        index++;
        end = _offsets[index];
      }

      blocks.Add(new SctpGapAckBlock((ushort)start, (ushort)end));
      index++;
    }

    return blocks;
  }

  public bool IsReceived(uint tsn)
  {
    if (SctpTsn.IsLessOrEqual(tsn, CumulativeTsnAck))
    {
      return true;
    }

    var offset = unchecked(tsn - CumulativeTsnAck);
    return _offsets.BinarySearch(offset) >= 0;
  }

  // Records a TSN the window has not seen. Use IsReceived and CanRecord first.
  public void Record(uint tsn)
  {
    var offset = unchecked(tsn - CumulativeTsnAck);
    if (offset == 1)
    {
      // The next expected TSN closes the gap at the cumulative point, which moves every offset.
      CumulativeTsnAck = SctpTsn.Add(CumulativeTsnAck, 1);
      for (var index = 0; index < _offsets.Count; index++)
      {
        _offsets[index] = unchecked(_offsets[index] - 1);
      }
    }
    else
    {
      var index = _offsets.BinarySearch(offset);
      if (index < 0)
      {
        _offsets.Insert(~index, offset);
      }
    }

    Absorb();
  }

  private void Absorb()
  {
    // A run that starts right after the cumulative point belongs to it, so the point moves on.
    while (_offsets.Count > 0 && _offsets[0] == 1)
    {
      _offsets.RemoveAt(0);
      CumulativeTsnAck = SctpTsn.Add(CumulativeTsnAck, 1);
      for (var index = 0; index < _offsets.Count; index++)
      {
        _offsets[index] = unchecked(_offsets[index] - 1);
      }
    }
  }
}
