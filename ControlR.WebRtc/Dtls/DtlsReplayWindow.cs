namespace ControlR.WebRtc.Dtls;

// The anti-replay sliding window of RFC 6347 section 4.1.2.6, 64 entries wide as that section
// prefers. Bit 0 is the highest sequence number accepted so far.
internal struct DtlsReplayWindow
{
  public const int Width = 64;

  private ulong _rightEdge;
  private ulong _seen;
  private bool _started;

  // True when the record is new or ahead of the window. The caller marks it only after the
  // record authenticates, as the same section requires.
  public readonly bool IsEligible(ulong sequence)
  {
    if (!_started || sequence > _rightEdge)
    {
      return true;
    }

    var distance = _rightEdge - sequence;
    return distance < Width && (_seen & (1UL << (int)distance)) == 0;
  }

  public void Mark(ulong sequence)
  {
    if (!_started)
    {
      _started = true;
      _rightEdge = sequence;
      _seen = 1;
      return;
    }

    if (sequence > _rightEdge)
    {
      var shift = sequence - _rightEdge;
      _seen = shift >= Width ? 0 : _seen << (int)shift;
      _rightEdge = sequence;
      _seen |= 1;
      return;
    }

    var distance = _rightEdge - sequence;
    if (distance < Width)
    {
      _seen |= 1UL << (int)distance;
    }
  }
}
