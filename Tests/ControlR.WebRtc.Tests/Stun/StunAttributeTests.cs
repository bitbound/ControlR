using System.Net;
using ControlR.WebRtc.Stun;

namespace ControlR.WebRtc.Tests.Stun;

public class StunAttributeTests
{
  [Fact]
  public void Create_WhenValueLengthNotMultipleOfFour_PadsWithZeros()
  {
    var attribute = StunAttribute.Create(0x0006, new byte[] { 0x61, 0x62, 0x63 });

    Assert.Equal(3, attribute.Length);
    Assert.Equal(new byte[] { 0x61, 0x62, 0x63, 0x00 }, attribute.PaddedValue.ToArray());
  }

  [Fact]
  public void Create_WithUint_WritesFourBigEndianBytes()
  {
    var attribute = StunAttribute.Create(StunAttributeType.Priority, 0x6E0001FFu);

    Assert.Equal(4, attribute.Length);
    Assert.Equal(Convert.FromHexString("6E0001FF"), attribute.PaddedValue.ToArray());
  }

  [Fact]
  public void Create_WithUlong_WritesEightBigEndianBytes()
  {
    var attribute = StunAttribute.Create(StunAttributeType.IceControlling, 0x932FF9B151263B36ul);

    Assert.Equal(8, attribute.Length);
    Assert.Equal(Convert.FromHexString("932FF9B151263B36"), attribute.PaddedValue.ToArray());
  }

  [Fact]
  public void Ctor_CopiesTheBufferSoLaterMutationDoesNotChangeTheValue()
  {
    var buffer = new byte[] { 0x01, 0x02, 0x03, 0x04 };
    var attribute = new StunAttribute(0x0006, 4, buffer);

    buffer[0] = 0xFF;

    Assert.Equal(new byte[] { 0x01, 0x02, 0x03, 0x04 }, attribute.PaddedValue.ToArray());
  }

  [Fact]
  public void Ctor_WhenLengthNegative_ThrowsArgumentOutOfRangeException()
  {
    Assert.Throws<ArgumentOutOfRangeException>(() => new StunAttribute(0x0006, -1, new byte[0]));
  }

  [Fact]
  public void Ctor_WhenPaddedValueNotLogicalLengthRoundedUp_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(() => new StunAttribute(0x0006, 9, new byte[11]));
    Assert.Throws<ArgumentException>(() => new StunAttribute(0x0006, 9, new byte[8]));
  }

  [Fact]
  public void ErrorCode_WhenCodeOutsideThreeToSixNineNine_ThrowsArgumentOutOfRangeException()
  {
    Assert.Throws<ArgumentOutOfRangeException>(() => StunAttribute.ErrorCode(299, "x"));
    Assert.Throws<ArgumentOutOfRangeException>(() => StunAttribute.ErrorCode(700, "x"));
  }

  [Fact]
  public void ErrorCode_WhenReasonPhraseAtLeast128Characters_ThrowsArgumentOutOfRangeException()
  {
    Assert.Throws<ArgumentOutOfRangeException>(() => StunAttribute.ErrorCode(400, new string('x', 128)));
  }

  [Fact]
  public void ErrorCode_WritesClassAndNumberBytesThenReason()
  {
    var attribute = StunAttribute.ErrorCode(487, "Role Conflict");
    var value = attribute.PaddedValue.ToArray();

    Assert.Equal(4 + "Role Conflict".Length, attribute.Length);
    Assert.Equal(0, value[0]);
    Assert.Equal(0, value[1]);
    Assert.Equal(4, value[2]);
    Assert.Equal(87, value[3]);
    Assert.Equal("Role Conflict"u8.ToArray(), value[4..(4 + 13)]);
    Assert.Equal(0, value[^1]);
  }

  [Fact]
  public void XorMappedAddress_WhenTransactionIdWrongLength_ThrowsArgumentException()
  {
    var endpoint = new IPEndPoint(IPAddress.Loopback, 3478);

    Assert.Throws<ArgumentException>(() => StunAttribute.XorMappedAddress(endpoint, new byte[8]));
  }
}
