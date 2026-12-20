using ControlR.WebRtc.Dtls;

namespace ControlR.WebRtc.Tests.Dtls;

public class DtlsSeenRecordsTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void IsNew_AfterAHighSequenceWasSeen_StillAcceptsLowerOnes()
  {
    var seen = new DtlsSeenRecords();
    seen.Add(0x0000_FFFF_FFFF_FFFF);

    // A forged record must not shut out the real ones, whatever sequence number it claims.
    Assert.True(seen.IsNew(0));
    Assert.True(seen.IsNew(1));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void IsNew_AfterMoreThanAWindowWasSeen_ForbidsOnlyTheRecentOnes()
  {
    var seen = new DtlsSeenRecords();
    for (ulong sequence = 0; sequence <= 64; sequence++)
    {
      seen.Add(sequence);
    }

    Assert.True(seen.IsNew(0));
    Assert.False(seen.IsNew(1));
    Assert.False(seen.IsNew(64));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void IsNew_UntilASequenceIsAdded_IsTrue()
  {
    var seen = new DtlsSeenRecords();

    Assert.True(seen.IsNew(0));
    seen.Add(0);
    Assert.False(seen.IsNew(0));
    Assert.True(seen.IsNew(1));
  }
}
