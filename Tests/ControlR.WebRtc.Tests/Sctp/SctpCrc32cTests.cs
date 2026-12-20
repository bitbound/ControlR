using ControlR.WebRtc.Sctp;

namespace ControlR.WebRtc.Tests.Sctp;

public class SctpCrc32cTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void ComputePacket_WhenGivenTheReferenceInitPacket_ReturnsTheValueInItsChecksumField()
  {
    // The sample code of RFC 9260 Appendix A, compiled outside this repository, produced this
    // packet with its checksum field already filled in.
    var packet = Convert.FromHexString("1388138800000000EB730B4C01000014DEADBEEF00100000FFFFFFFF0000002A");

    Assert.Equal(0x4C0B73EBu, SctpCrc32c.ComputePacket(packet));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Compute_WhenGivenTheStandardCheckValue_ReturnsTheCastagnoliValue()
  {
    // The check value of CRC-32C over "123456789" is 0xE3069283, which is what RFC 9260 Appendix A
    // computes before its final byte swap.
    Assert.Equal(0xE3069283u, SctpCrc32c.Compute("123456789"u8));
  }
}
