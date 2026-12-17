namespace ControlR.WebRtc.Sctp;

// The congestion window, the slow start threshold, and the retransmission timeout of RFC 9260
// sections 6.3.1 and 7.2. The association is single homed, so one set covers the whole peer.
internal sealed class SctpTransmissionControl
{
  private const double RoundTripTimeAlpha = 0.125;
  private const double RoundTripTimeBeta = 0.25;

  private static readonly TimeSpan _clockGranularity = TimeSpan.FromMilliseconds(1);

  private readonly TimeSpan _maximumTimeout;
  private readonly TimeSpan _minimumTimeout;
  private readonly int _pathMaximumDataChunkSize;

  private bool _hasRoundTripMeasurement;
  private TimeSpan _retransmissionTimeout;
  private TimeSpan _roundTripTimeVariation;
  private TimeSpan _smoothedRoundTripTime;

  public SctpTransmissionControl(
      int pathMaximumDataChunkSize,
      TimeSpan initialTimeout,
      TimeSpan minimumTimeout,
      TimeSpan maximumTimeout)
  {
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pathMaximumDataChunkSize);
    ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(minimumTimeout, TimeSpan.Zero);
    ArgumentOutOfRangeException.ThrowIfLessThan(maximumTimeout, minimumTimeout);

    _pathMaximumDataChunkSize = pathMaximumDataChunkSize;
    _minimumTimeout = minimumTimeout;
    _maximumTimeout = maximumTimeout;
    _retransmissionTimeout = Clamp(initialTimeout);
    CongestionWindow = InitialCongestionWindow(pathMaximumDataChunkSize);

    // RFC 9260 section 7.2.1 starts the slow start threshold arbitrarily high.
    SlowStartThreshold = uint.MaxValue;
  }

  public uint CongestionWindow { get; private set; }
  public int ErrorCounter { get; private set; }
  public uint FastRecoveryExitTsn { get; private set; }
  public bool InFastRecovery { get; private set; }
  public uint PartialBytesAcked { get; private set; }
  public TimeSpan RetransmissionTimeout => _retransmissionTimeout;
  public uint SlowStartThreshold { get; private set; }

  // RFC 9260 section 7.2.1 fixes the initial window for an IPv4 peer at min(4 * PMDCS,
  // max(2 * PMDCS, 4404)). The transport hides the address family, so the IPv4 value applies.
  public static uint InitialCongestionWindow(int pathMaximumDataChunkSize)
  {
    return (uint)Math.Min(4 * pathMaximumDataChunkSize, Math.Max(2 * pathMaximumDataChunkSize, 4404));
  }

  public void EnterFastRecovery(uint highestOutstandingTsn)
  {
    if (InFastRecovery)
    {
      return;
    }

    HalveWindow();
    InFastRecovery = true;
    FastRecoveryExitTsn = highestOutstandingTsn;
  }

  public void OnAcknowledgement(uint newlyAcknowledgedBytes, uint flightsizeBefore, uint cumulativeTsnAck, bool everythingAcknowledged)
  {
    if (InFastRecovery && SctpTsn.IsGreaterOrEqual(cumulativeTsnAck, FastRecoveryExitTsn))
    {
      InFastRecovery = false;
    }

    // RFC 9260 sections 7.2.1 and 7.2.2 grow the window only while it was fully used.
    var fullyUtilized = flightsizeBefore >= CongestionWindow;
    if (CongestionWindow <= SlowStartThreshold)
    {
      if (fullyUtilized && !InFastRecovery)
      {
        CongestionWindow += Math.Min(newlyAcknowledgedBytes, (uint)_pathMaximumDataChunkSize);
      }
    }
    else
    {
      PartialBytesAcked += newlyAcknowledgedBytes;
      if (PartialBytesAcked >= CongestionWindow)
      {
        if (fullyUtilized)
        {
          PartialBytesAcked -= CongestionWindow;
          CongestionWindow += (uint)_pathMaximumDataChunkSize;
        }
        else
        {
          PartialBytesAcked = CongestionWindow;
        }
      }
    }

    if (everythingAcknowledged)
    {
      PartialBytesAcked = 0;
    }
  }

  // RFC 9260 section 7.2.3 sends the window back to one packet after a timeout, and section
  // 6.3.3 rule E2 doubles the timeout.
  public void OnTimeout()
  {
    SlowStartThreshold = Math.Max(CongestionWindow / 2, (uint)(4 * _pathMaximumDataChunkSize));
    CongestionWindow = (uint)_pathMaximumDataChunkSize;
    PartialBytesAcked = 0;
    InFastRecovery = false;
    _retransmissionTimeout = Clamp(TimeSpan.FromTicks(_retransmissionTimeout.Ticks * 2));
    ErrorCounter++;
  }

  // RFC 9260 section 8.1 clears the error counter whenever data is acknowledged.
  public void ResetErrorCounter()
  {
    ErrorCounter = 0;
  }

  // RFC 9260 section 6.3.1 rules C2, C3, C6, and G1.
  public void UpdateRoundTripTime(TimeSpan measurement)
  {
    if (!_hasRoundTripMeasurement)
    {
      _smoothedRoundTripTime = measurement;
      _roundTripTimeVariation = TimeSpan.FromTicks(measurement.Ticks / 2);
      _hasRoundTripMeasurement = true;
    }
    else
    {
      var difference = _smoothedRoundTripTime - measurement;
      if (difference < TimeSpan.Zero)
      {
        difference = -difference;
      }

      // Rule C3 uses the smoothed value from before this update to compute the variation.
      var variation = (1 - RoundTripTimeBeta) * _roundTripTimeVariation.Ticks + (RoundTripTimeBeta * difference.Ticks);
      var smoothed = (1 - RoundTripTimeAlpha) * _smoothedRoundTripTime.Ticks + (RoundTripTimeAlpha * measurement.Ticks);
      _roundTripTimeVariation = TimeSpan.FromTicks((long)variation);
      _smoothedRoundTripTime = TimeSpan.FromTicks((long)smoothed);
    }

    if (_roundTripTimeVariation < _clockGranularity)
    {
      _roundTripTimeVariation = _clockGranularity;
    }

    _retransmissionTimeout = Clamp(_smoothedRoundTripTime + TimeSpan.FromTicks(4 * _roundTripTimeVariation.Ticks));
  }

  private TimeSpan Clamp(TimeSpan timeout)
  {
    if (timeout < _minimumTimeout)
    {
      return _minimumTimeout;
    }

    return timeout > _maximumTimeout ? _maximumTimeout : timeout;
  }

  private void HalveWindow()
  {
    SlowStartThreshold = Math.Max(CongestionWindow / 2, (uint)(4 * _pathMaximumDataChunkSize));
    CongestionWindow = SlowStartThreshold;
    PartialBytesAcked = 0;
  }
}
