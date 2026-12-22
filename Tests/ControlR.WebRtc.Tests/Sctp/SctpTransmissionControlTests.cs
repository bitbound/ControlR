using ControlR.WebRtc.Sctp;

namespace ControlR.WebRtc.Tests.Sctp;

public class SctpTransmissionControlTests
{
  private static readonly TimeSpan _maximumTimeout = TimeSpan.FromSeconds(60);
  private static readonly TimeSpan _minimumTimeout = TimeSpan.FromSeconds(1);

  [OptInFact("ControlR_RunWebRtcTests")]
  public void CongestionWindow_WhenTheAssociationStarts_IsTheInitialWindowOfRfc9260Section721()
  {
    var control = Create(pathMaximumDataChunkSize: 1000);

    // min(4 * PMDCS, max(2 * PMDCS, 4404)) for an IPv4 peer.
    Assert.Equal(4000u, control.CongestionWindow);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void CongestionWindow_WhenTheChunkIsLarge_IsCappedByTheFloorOfTheFormula()
  {
    var control = Create(pathMaximumDataChunkSize: 1200);

    // min(4 * PMDCS, max(2 * PMDCS, 4404)) is 4404 once four chunks would exceed it.
    Assert.Equal(4404u, control.CongestionWindow);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void EnterFastRecovery_WhenAlreadyInRecovery_LeavesTheWindowAlone()
  {
    // RFC 9260 section 7.2.4 step 6 does not cut the window again inside fast recovery.
    var control = Create(pathMaximumDataChunkSize: 1000);
    control.EnterFastRecovery(500);
    var afterFirstEvent = control.CongestionWindow;

    control.EnterFastRecovery(600);

    Assert.Equal(afterFirstEvent, control.CongestionWindow);
    Assert.Equal(500u, control.FastRecoveryExitTsn);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void EnterFastRecovery_WhenTheWindowIsNotInRecovery_HalvesItAndRecordsTheExitPoint()
  {
    // RFC 9260 section 7.2.3 and section 7.2.4 step 6.
    var control = Create(pathMaximumDataChunkSize: 1000);
    for (var index = 0; index < 10; index++)
    {
      control.OnAcknowledgement(400, control.CongestionWindow, (uint)index, everythingAcknowledged: false);
    }

    Assert.Equal(8000u, control.CongestionWindow);

    control.EnterFastRecovery(highestOutstandingTsn: 500);

    Assert.True(control.InFastRecovery);
    Assert.Equal(4000u, control.CongestionWindow);
    Assert.Equal(4000u, control.SlowStartThreshold);
    Assert.Equal(500u, control.FastRecoveryExitTsn);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void OnAcknowledgement_WhenTheCumulativePointReachesTheExitPoint_LeavesFastRecovery()
  {
    var control = Create(pathMaximumDataChunkSize: 1000);
    control.EnterFastRecovery(500);

    control.OnAcknowledgement(0, control.CongestionWindow, cumulativeTsnAck: 499, everythingAcknowledged: false);
    Assert.True(control.InFastRecovery);

    control.OnAcknowledgement(0, control.CongestionWindow, cumulativeTsnAck: 500, everythingAcknowledged: false);
    Assert.False(control.InFastRecovery);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void OnAcknowledgement_WhenTheWindowWasFullyUsed_GrowsByTheAcknowledgedBytes()
  {
    // RFC 9260 section 7.2.1 grows the window by at most the acknowledged bytes and one chunk.
    var control = Create(pathMaximumDataChunkSize: 1000);
    var before = control.CongestionWindow;

    control.OnAcknowledgement(newlyAcknowledgedBytes: 400, flightsizeBefore: before, cumulativeTsnAck: 1, everythingAcknowledged: false);

    Assert.Equal(before + 400, control.CongestionWindow);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void OnAcknowledgement_WhenTheWindowWasNotFullyUsed_LeavesTheWindowAlone()
  {
    var control = Create(pathMaximumDataChunkSize: 1000);
    var before = control.CongestionWindow;

    control.OnAcknowledgement(newlyAcknowledgedBytes: 400, flightsizeBefore: before - 1, cumulativeTsnAck: 1, everythingAcknowledged: false);

    Assert.Equal(before, control.CongestionWindow);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void OnTimeout_WhenTheTimeoutReachesTheMaximum_StopsDoubling()
  {
    var control = Create(pathMaximumDataChunkSize: 1000);
    for (var index = 0; index < 20; index++)
    {
      control.OnTimeout();
    }

    Assert.Equal(_maximumTimeout, control.RetransmissionTimeout);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void OnTimeout_WhenTheTimerExpires_SendsTheWindowBackToOneChunkAndDoublesTheTimeout()
  {
    // RFC 9260 section 7.2.3 and section 6.3.3 rule E2.
    var control = Create(pathMaximumDataChunkSize: 1000);
    var before = control.RetransmissionTimeout;

    control.OnTimeout();

    Assert.Equal(1000u, control.CongestionWindow);
    Assert.Equal(4000u, control.SlowStartThreshold);
    Assert.Equal(before * 2, control.RetransmissionTimeout);
    Assert.Equal(1, control.ErrorCounter);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void ResetErrorCounter_WhenDataIsAcknowledged_ClearsTheCounter()
  {
    // RFC 9260 section 8.1 clears the counter whenever a DATA chunk is acknowledged.
    var control = Create(pathMaximumDataChunkSize: 1000);
    control.OnTimeout();
    control.OnTimeout();

    control.ResetErrorCounter();

    Assert.Equal(0, control.ErrorCounter);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void UpdateRoundTripTime_WhenTheFirstMeasurementArrives_SetsTheTimeoutFromIt()
  {
    // RFC 9260 section 6.3.1 rule C2 takes SRTT = R and RTTVAR = R / 2.
    var control = Create(pathMaximumDataChunkSize: 1000);

    control.UpdateRoundTripTime(TimeSpan.FromMilliseconds(400));

    Assert.Equal(TimeSpan.FromMilliseconds(1200), control.RetransmissionTimeout);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void UpdateRoundTripTime_WhenTheResultFallsBelowTheMinimum_ClampsIt()
  {
    // RFC 9260 section 6.3.1 rule C6 rounds a small timeout up to RTO.Min.
    var control = Create(pathMaximumDataChunkSize: 1000);

    control.UpdateRoundTripTime(TimeSpan.FromMilliseconds(10));

    Assert.Equal(_minimumTimeout, control.RetransmissionTimeout);
  }

  private static SctpTransmissionControl Create(int pathMaximumDataChunkSize)
  {
    return new SctpTransmissionControl(pathMaximumDataChunkSize, TimeSpan.FromSeconds(1), _minimumTimeout, _maximumTimeout);
  }
}
