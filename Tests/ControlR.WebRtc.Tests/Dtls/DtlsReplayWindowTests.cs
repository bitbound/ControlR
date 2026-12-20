using ControlR.WebRtc.Dtls;

namespace ControlR.WebRtc.Tests.Dtls;

public class DtlsReplayWindowTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void IsEligible_AfterASequenceWasMarked_RejectsIt()
  {
    var window = new DtlsReplayWindow();
    window.Mark(7);

    Assert.False(window.IsEligible(7));
    Assert.True(window.IsEligible(8));
    Assert.True(window.IsEligible(6));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void IsEligible_BeforeAnythingWasMarked_AcceptsAnySequence()
  {
    var window = new DtlsReplayWindow();

    Assert.True(window.IsEligible(0));
    Assert.True(window.IsEligible(1_000_000));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void IsEligible_WhenASequenceIsMoreThanAWindowBehindTheEdge_RejectsIt()
  {
    var window = new DtlsReplayWindow();
    window.Mark(100);

    // The 64-entry window reaches back from the highest sequence accepted (RFC 6347 section 4.1.2.6).
    Assert.False(window.IsEligible(100 - DtlsReplayWindow.Width));
    Assert.True(window.IsEligible(101 - DtlsReplayWindow.Width));
    Assert.False(window.IsEligible(100));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Mark_WhenSequencesArriveOutOfOrder_KeepsEachOne()
  {
    var window = new DtlsReplayWindow();
    window.Mark(10);
    window.Mark(8);
    window.Mark(9);

    Assert.False(window.IsEligible(8));
    Assert.False(window.IsEligible(9));
    Assert.False(window.IsEligible(10));
    Assert.True(window.IsEligible(7));
    Assert.True(window.IsEligible(11));
  }
}
