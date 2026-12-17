using System.Buffers.Binary;
using System.Net;
using System.Text;
using ControlR.WebRtc.Stun;

namespace ControlR.WebRtc.Tests.Stun;

// The three pinned vectors are copied from RFC 5769 sections 2.1, 2.2, and 2.3, cross-checked
// against the raw text in the reference specs folder and the pion rfc5769_test.go fixtures.
public class StunMessageTests
{
  private const string IceRequestPassword = "VOkJxbRl1RmTxUk/WvJxBt";

  private static readonly byte[] _iceControlledValue = Convert.FromHexString("932FF9B151263B36");
  private static readonly byte[] _priorityValue = Convert.FromHexString("6E0001FF");
  private static readonly byte[] _requestTransactionId = Convert.FromHexString("B7E7A701BC34D686FA87DFAE");
  private static readonly byte[] _responseTransactionId = Convert.FromHexString("B7E7A701BC34D686FA87DFAE");
  private static readonly byte[] _rfc5769Ipv4Response = Convert.FromHexString(
    "0101003C2112A442" +
    "B7E7A701BC34D686FA87DFAE" +
    "8022000B7465737420766563746F7220" +
    "002000080001A147E112A643" +
    "000800142B91F599FD9E90C38C7489F92AF9BA53F06BE7D7" +
    "80280004C07D4C96");
  private static readonly byte[] _rfc5769Ipv6Response = Convert.FromHexString(
    "010100482112A442" +
    "B7E7A701BC34D686FA87DFAE" +
    "8022000B7465737420766563746F7220" +
    "002000140002A1470113A9FAA5D3F179BC25F4B5BED2B9D9" +
    "00080014A382954E4BE67BF11784C97C8292C275BFE3ED41" +
    "80280004C8FB0B4C");
  private static readonly byte[] _rfc5769Request = Convert.FromHexString(
    "000100582112A442" +
    "B7E7A701BC34D686FA87DFAE" +
    "802200105354554E207465737420636C69656E74" +
    "002400046E0001FF" +
    "80290008932FF9B151263B36" +
    "000600096576746A3A68367659202020" +
    "000800149AEAA70CBFD8CB56781EF2B5B2D3F249C1B571A2" +
    "80280004E57A3BCF");

  [Fact]
  public void Ctor_WhenMessageTypeIsNotBinding_ThrowsArgumentException()
  {
    var attributes = Array.Empty<StunAttribute>();
    var transactionId = new byte[12];

    Assert.Throws<ArgumentException>(() => new StunMessage((StunMessageType)0x0009, transactionId, attributes));
  }

  [Fact]
  public void Ctor_WhenTransactionIdWrongLength_ThrowsArgumentException()
  {
    var attributes = Array.Empty<StunAttribute>();

    Assert.Throws<ArgumentException>(() => new StunMessage(StunMessageType.BindingRequest, new byte[8], attributes));
  }

  [Fact]
  public void GenerateTransactionId_ReturnsTwelveDistinctBytes()
  {
    var first = StunMessage.GenerateTransactionId();
    var second = StunMessage.GenerateTransactionId();

    Assert.Equal(12, first.Length);
    Assert.NotEqual(first, second);
  }

  [Fact]
  public void GetUnknownComprehensionRequiredAttributes_WhenUnknownCompulsoryAttributePresent_ReportsIt()
  {
    var message = BuildRequest([StunAttribute.Create(0x002E, new byte[4])]);

    Assert.Equal([0x002E], message.GetUnknownComprehensionRequiredAttributes());
  }

  [Fact]
  public void GetUnknownComprehensionRequiredAttributes_WhenUnknownOptionalAttributePresent_ReturnsNothing()
  {
    var message = BuildRequest([StunAttribute.Create(0x8030, new byte[4])]);

    Assert.Empty(message.GetUnknownComprehensionRequiredAttributes());
  }

  [Fact]
  public void TryGetEndpoint_WhenMappedAddressNotXored_Decodes()
  {
    var value = new byte[8];
    value[1] = 0x01;
    BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(2), 3478);
    new byte[] { 192, 0, 2, 1 }.CopyTo(value, 4);
    var message = BuildResponse([StunAttribute.Create(StunAttributeType.MappedAddress, value)]);

    Assert.True(message.TryGetEndpoint(StunAttributeType.MappedAddress, out var endpoint));
    Assert.Equal("192.0.2.1:3478", endpoint?.ToString());
  }

  [Fact]
  public void TryGetErrorCode_WhenErrorCodeAttributePresent_DecodesClassAndNumber()
  {
    var message = BuildErrorResponse([StunAttribute.ErrorCode(487, "Role Conflict")]);

    Assert.True(message.TryGetErrorCode(out var errorCode));
    Assert.Equal(487, errorCode?.Code);
    Assert.Equal("Role Conflict", errorCode?.ReasonPhrase);
  }

  [Fact]
  public void TryParse_Rfc5769Ipv4ResponseWithPassword_DecodesAttributes()
  {
    Assert.True(TryParse(_rfc5769Ipv4Response, "VOkJxbRl1RmTxUk/WvJxBt", true, out var message, out _));

    Assert.Equal(StunMessageType.BindingSuccessResponse, message!.MessageType);
    Assert.Equal(_responseTransactionId, message.TransactionId.ToArray());
    Assert.True(message.TryGetString(StunAttributeType.Software, out var software));
    Assert.Equal("test vector", software);
    Assert.True(message.TryGetEndpoint(StunAttributeType.XorMappedAddress, out var endpoint));
    Assert.Equal(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 32853), endpoint);
  }

  [Fact]
  public void TryParse_Rfc5769Ipv6ResponseWithPassword_DecodesMappedAddress()
  {
    Assert.True(TryParse(_rfc5769Ipv6Response, "VOkJxbRl1RmTxUk/WvJxBt", true, out var message, out _));

    Assert.True(message!.TryGetEndpoint(StunAttributeType.XorMappedAddress, out var endpoint));
    Assert.Equal(new IPEndPoint(IPAddress.Parse("2001:db8:1234:5678:11:2233:4455:6677"), 32853), endpoint);
  }

  [Fact]
  public void TryParse_Rfc5769RequestWithoutPassword_FailsBecauseIntegrityUnverifiable()
  {
    Assert.False(TryParse(_rfc5769Request, (string?)null, false, out _, out var error));
    Assert.NotNull(error);
  }

  [Fact]
  public void TryParse_Rfc5769RequestWithPassword_DecodesAttributes()
  {
    Assert.True(TryParse(_rfc5769Request, IceRequestPassword, true, out var message, out _));

    Assert.Equal(StunMessageType.BindingRequest, message!.MessageType);
    Assert.True(message.IsRequest);
    Assert.Equal(_requestTransactionId, message.TransactionId.ToArray());
    Assert.True(message.TryGetString(StunAttributeType.Software, out var software));
    Assert.Equal("STUN test client", software);
    Assert.True(message.TryGetUInt32(StunAttributeType.Priority, out var priority));
    Assert.Equal(0x6E0001FFu, priority);
    Assert.True(message.TryGetUInt64(StunAttributeType.IceControlled, out var tiebreaker));
    Assert.Equal(0x932FF9B151263B36ul, tiebreaker);
    Assert.True(message.TryGetAttribute(StunAttributeType.Username, out var username));
    Assert.Equal(9, username!.Length);
    Assert.Equal("evtj:h6vY"u8.ToArray(), username.PaddedValue[..9].ToArray());
    Assert.Equal([0x20, 0x20, 0x20], username.PaddedValue[9..].ToArray());
  }

  [Fact]
  public void TryParse_WhenAttributeLengthNotMultipleOfFour_ParsesAndIgnoresPadding()
  {
    // The Length field is the value length prior to padding, so 11 is legal; only the padded span
    // is consumed and the receiver ignores the pad byte. RFC 8489 section 8.
    var message = BuildRequest([SoftwareAttribute("test vector", 0xAB)]);

    Assert.True(TryParse(message.Write(), out var parsed, out _));
    Assert.True(parsed!.TryGetString(StunAttributeType.Software, out var software));
    Assert.Equal("test vector", software);
  }

  [Fact]
  public void TryParse_WhenAttributeTruncated_Fails()
  {
    var data = _rfc5769Ipv4Response.ToArray();
    data[^5] = 0x0C;

    Assert.False(TryParse(data, out _, out var error));
    Assert.Contains("extends past", error, StringComparison.Ordinal);
  }

  [Fact]
  public void TryParse_WhenComprehensionRequiredAttributeDuplicated_Fails()
  {
    var message = BuildRequest([
      StunAttribute.Create(StunAttributeType.Username, "remote:local"),
      StunAttribute.Create(StunAttributeType.Username, "remote:other"),
    ]);

    Assert.False(TryParse(message.Write(), (string?)null, false, out _, out var error));
    Assert.Contains("more than once", error, StringComparison.Ordinal);
  }

  [Fact]
  public void TryParse_WhenFingerprintAttributeLengthWrong_Fails()
  {
    var data = _rfc5769Ipv4Response.ToArray();
    data[^5] = 0x00;

    Assert.False(TryParse(data, IceRequestPassword, false, out _, out var error));
    Assert.Contains("4-byte", error, StringComparison.Ordinal);
  }

  [Fact]
  public void TryParse_WhenFingerprintAttributeNotLast_Fails()
  {
    var data = _rfc5769Ipv4Response[..^8];
    var trailing = new byte[data.Length + 8];
    data.CopyTo(trailing, 0);
    trailing[^8] = 0x80;
    trailing[^7] = 0x22;
    trailing[^2] = 0x04;
    trailing[^1] = 0x41;

    Assert.False(TryParse(trailing, out _, out var error));
    Assert.NotNull(error);
  }

  [Fact]
  public void TryParse_WhenFirstTwoBitsSet_Fails()
  {
    var data = _rfc5769Ipv4Response.ToArray();
    data[0] = 0xC1;

    Assert.False(TryParse(data, out _, out var error));
    Assert.Equal("The first two bits of a STUN message must be zero. RFC 8489 section 5.", error);
  }

  [Fact]
  public void TryParse_WhenIntegrityPresentWithoutPassword_Fails()
  {
    Assert.False(TryParse(_rfc5769Ipv4Response, (string?)null, false, out _, out var error));
    Assert.Contains("password", error, StringComparison.Ordinal);
  }

  [Fact]
  public void TryParse_WhenIntegrityRequiredButAbsent_Fails()
  {
    var data = BuildResponse([StunAttribute.Create(StunAttributeType.XorMappedAddress, new byte[8])]).Write();

    Assert.False(TryParse(data, "any", true, out _, out var error));
    Assert.Contains("9.1.3", error, StringComparison.Ordinal);
  }

  [Fact]
  public void TryParse_WhenMagicCookieWrong_Fails()
  {
    var data = _rfc5769Ipv4Response.ToArray();
    data[7] = 0x43;

    Assert.False(TryParse(data, out _, out var error));
    Assert.Contains("magic cookie", error, StringComparison.Ordinal);
  }

  [Fact]
  public void TryParse_WhenMessageLengthFieldMismatch_Fails()
  {
    var data = _rfc5769Ipv4Response.ToArray();
    data[3] = 0x40;

    Assert.False(TryParse(data, out _, out var error));
    Assert.Contains("datagram size", error, StringComparison.Ordinal);
  }

  [Fact]
  public void TryParse_WhenMethodNotBinding_Fails()
  {
    var data = _rfc5769Ipv4Response.ToArray();
    data[1] = 0x09;

    Assert.False(TryParse(data, out _, out var error));
    Assert.Contains("Binding", error, StringComparison.Ordinal);
  }

  [Fact]
  public void TryParse_WhenResponseCarriesUsername_Fails()
  {
    var message = BuildResponse([StunAttribute.Create(StunAttributeType.Username, "remote:local")]);

    Assert.False(TryParse(message.Write(), (string?)null, false, out _, out var error));
    Assert.Contains("USERNAME", error, StringComparison.Ordinal);
  }

  [Fact]
  public void TryParse_WhenTamperedIpv4ResponsePayload_FailsIntegrity()
  {
    var data = _rfc5769Ipv4Response.ToArray();
    data[2 + 20 + 4] ^= 0x01;

    Assert.False(TryParse(data, "VOkJxbRl1RmTxUk/WvJxBt", false, out _, out var error));
    Assert.NotNull(error);
  }

  [Fact]
  public void TryParse_WhenTruncatedBelowHeader_Fails()
  {
    Assert.False(TryParse(_rfc5769Ipv4Response[..10], out _, out var error));
    Assert.Contains("20-byte header", error, StringComparison.Ordinal);
  }

  [Fact]
  public void WriteSigned_Rfc5769Ipv4Response_AttributeOrderReproducesVectorBytes()
  {
    var message = BuildResponse([
      SoftwareAttribute("test vector", 0x20),
      StunAttribute.XorMappedAddress(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 32853), _responseTransactionId),
    ]);

    Assert.Equal(_rfc5769Ipv4Response, message.WriteSigned("VOkJxbRl1RmTxUk/WvJxBt", StunIntegrityAlgorithm.Sha1));
  }

  [Fact]
  public void WriteSigned_Rfc5769Ipv6Response_AttributeOrderReproducesVectorBytes()
  {
    var message = BuildResponse([
      SoftwareAttribute("test vector", 0x20),
      StunAttribute.XorMappedAddress(new IPEndPoint(IPAddress.Parse("2001:db8:1234:5678:11:2233:4455:6677"), 32853), _responseTransactionId),
    ]);

    Assert.Equal(_rfc5769Ipv6Response, message.WriteSigned("VOkJxbRl1RmTxUk/WvJxBt", StunIntegrityAlgorithm.Sha1));
  }

  [Fact]
  public void WriteSigned_Rfc5769Request_AttributeOrderReproducesVectorBytes()
  {
    var usernamePadded = new byte[12];
    "evtj:h6vY"u8.CopyTo(usernamePadded);
    usernamePadded[9] = 0x20;
    usernamePadded[10] = 0x20;
    usernamePadded[11] = 0x20;
    var message = BuildRequest([
      StunAttribute.Create(StunAttributeType.Software, "STUN test client"),
      new StunAttribute(StunAttributeType.Priority, 4, _priorityValue),
      new StunAttribute(StunAttributeType.IceControlled, 8, _iceControlledValue),
      new StunAttribute(StunAttributeType.Username, 9, usernamePadded),
    ]);

    Assert.Equal(_rfc5769Request, message.WriteSigned(IceRequestPassword, StunIntegrityAlgorithm.Sha1));
  }

  [Fact]
  public void WriteSigned_Sha256RoundTrip_VerifiesAndTamperingFails()
  {
    var message = BuildRequest([StunAttribute.Create(StunAttributeType.Username, "remote:local")]);

    var signed = message.WriteSigned("passw0rd", StunIntegrityAlgorithm.Sha256);
    Assert.True(StunMessage.TryParse(signed, "passw0rd", true, out _, out _));

    var tampered = signed.ToArray();
    tampered[24] ^= 0x01;
    Assert.False(StunMessage.TryParse(tampered, "passw0rd", true, out _, out _));
  }

  [Fact]
  public void WriteSigned_WhenMessageAlreadyCarriesIntegrity_ThrowsInvalidOperationException()
  {
    var message = BuildRequest([StunAttribute.Create(StunAttributeType.MessageIntegrity, new byte[20])]);

    Assert.Throws<InvalidOperationException>(() => message.WriteSigned("passw0rd", StunIntegrityAlgorithm.Sha1));
  }

  [Fact]
  public void Write_ThenTryParse_PreservesAttributes()
  {
    var message = BuildErrorResponse([StunAttribute.ErrorCode(487, "Role Conflict"), StunAttribute.Create(StunAttributeType.UnknownAttributes, new byte[] { 0x00, 0x2E, 0x00, 0x00 })]);

    Assert.True(StunMessage.TryParse(message.Write(), out var parsed, out _));

    Assert.True(parsed!.TryGetErrorCode(out var errorCode));
    Assert.Equal(new StunErrorCode(487, "Role Conflict"), errorCode);
    Assert.True(parsed.TryGetAttribute(StunAttributeType.UnknownAttributes, out var unknown));
    Assert.Equal(4, unknown!.Length);
  }

  private static StunMessage BuildErrorResponse(IEnumerable<StunAttribute> attributes)
  {
    return new StunMessage(StunMessageType.BindingErrorResponse, _responseTransactionId, [.. attributes]);
  }

  private static StunMessage BuildRequest(IEnumerable<StunAttribute> attributes)
  {
    return new StunMessage(StunMessageType.BindingRequest, _requestTransactionId, [.. attributes]);
  }

  private static StunMessage BuildResponse(IEnumerable<StunAttribute> attributes)
  {
    return new StunMessage(StunMessageType.BindingSuccessResponse, _responseTransactionId, [.. attributes]);
  }

  private static StunAttribute SoftwareAttribute(string value, byte padding)
  {
    // RFC 5769 pads the 11-byte "test vector" SOFTWARE value with 0x20. The padding content is
    // ignored by receivers; the vector is reproduced byte-for-byte by echoing it. RFC 8489 section 8.
    var padded = new byte[(value.Length + 3) / 4 * 4];
    Encoding.UTF8.GetBytes(value).CopyTo(padded);
    for (var i = value.Length; i < padded.Length; i++)
    {
      padded[i] = padding;
    }

    return new StunAttribute(StunAttributeType.Software, value.Length, padded);
  }

  private static bool TryParse(ReadOnlySpan<byte> data, out StunMessage? message, out string? error)
  {
    return StunMessage.TryParse(data, out message, out error);
  }

  private static bool TryParse(ReadOnlySpan<byte> data, string? password, bool requireMessageIntegrity, out StunMessage? message, out string? error)
  {
    return StunMessage.TryParse(data, password, requireMessageIntegrity, out message, out error);
  }
}
