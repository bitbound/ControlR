using ControlR.WebRtc.Sctp;

namespace ControlR.WebRtc.Tests.Sctp;

// RFC 9260 section 3.2 assigns the chunk type values. The numbers are not contiguous, so a wrong
// one would let both endpoints agree with each other and still be unreadable to a real stack.
public class SctpChunkTypeTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void WireValue_MatchesTheValueRfc9260Section32Assigns()
  {
    Assert.Equal(0, (byte)SctpChunkType.Data);
    Assert.Equal(1, (byte)SctpChunkType.Init);
    Assert.Equal(2, (byte)SctpChunkType.InitAcknowledgement);
    Assert.Equal(3, (byte)SctpChunkType.SelectiveAcknowledgement);
    Assert.Equal(4, (byte)SctpChunkType.Heartbeat);
    Assert.Equal(5, (byte)SctpChunkType.HeartbeatAcknowledgement);
    Assert.Equal(6, (byte)SctpChunkType.Abort);
    Assert.Equal(7, (byte)SctpChunkType.Shutdown);
    Assert.Equal(8, (byte)SctpChunkType.ShutdownAcknowledgement);
    Assert.Equal(9, (byte)SctpChunkType.OperationError);
    Assert.Equal(10, (byte)SctpChunkType.CookieEcho);
    Assert.Equal(11, (byte)SctpChunkType.CookieAcknowledgement);
    Assert.Equal(14, (byte)SctpChunkType.ShutdownComplete);
  }
}
