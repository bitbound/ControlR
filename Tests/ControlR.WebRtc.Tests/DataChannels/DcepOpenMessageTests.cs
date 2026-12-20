using ControlR.WebRtc.DataChannels;

namespace ControlR.WebRtc.Tests.DataChannels;

public class DcepOpenMessageTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void Encode_WhenTheLabelIsTooLong_BlamesTheLabel()
  {
    var exception = Assert.Throws<ArgumentException>(
        () => DcepOpenMessage.Encode(
            new byte[DcepOpenMessage.HeaderLength],
            DcepChannelType.Reliable,
            priority: 0,
            reliabilityParameter: 0,
            label: new string('l', ushort.MaxValue + 1),
            protocol: string.Empty));

    Assert.Equal("label", exception.ParamName);
  }
  [OptInFact("ControlR_RunWebRtcTests")]
  public void Encode_WhenTheProtocolIsTooLong_BlamesTheProtocol()
  {
    var exception = Assert.Throws<ArgumentException>(
        () => DcepOpenMessage.Encode(
            new byte[DcepOpenMessage.HeaderLength],
            DcepChannelType.Reliable,
            priority: 0,
            reliabilityParameter: 0,
            label: string.Empty,
            protocol: new string('p', ushort.MaxValue + 1)));

    Assert.Equal("protocol", exception.ParamName);
  }

}
