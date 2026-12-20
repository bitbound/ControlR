using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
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

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Ctor_WhenTheTypeIsATurnMethod_ConstructsTheMessage()
  {
    var message = new StunMessage(StunMessageType.AllocateRequest, new byte[12], []);

    Assert.Equal(StunMessageType.AllocateRequest, message.MessageType);
    Assert.True(message.IsRequest);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Ctor_WhenTheTypeNamesAMethodOrClassThatIsNotDefined_ThrowsArgumentException()
  {
    var attributes = Array.Empty<StunAttribute>();
    var transactionId = new byte[12];

    // Send exists as an indication only, and method 0x21 is not a method at all.
    Assert.Throws<ArgumentException>(() => new StunMessage((StunMessageType)0x0006, transactionId, attributes));
    Assert.Throws<ArgumentException>(() => new StunMessage((StunMessageType)0x0021, transactionId, attributes));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Ctor_WhenTransactionIdWrongLength_ThrowsArgumentException()
  {
    var attributes = Array.Empty<StunAttribute>();

    Assert.Throws<ArgumentException>(() => new StunMessage(StunMessageType.BindingRequest, new byte[8], attributes));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void GenerateTransactionId_ReturnsTwelveDistinctBytes()
  {
    var first = StunMessage.GenerateTransactionId();
    var second = StunMessage.GenerateTransactionId();

    Assert.Equal(12, first.Length);
    Assert.NotEqual(first, second);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void GetUnknownComprehensionRequiredAttributes_WhenUnknownCompulsoryAttributePresent_ReportsIt()
  {
    var message = BuildRequest([StunAttribute.Create(0x002E, new byte[4])]);

    Assert.Equal([0x002E], message.GetUnknownComprehensionRequiredAttributes());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void GetUnknownComprehensionRequiredAttributes_WhenUnknownOptionalAttributePresent_ReturnsNothing()
  {
    var message = BuildRequest([StunAttribute.Create(0x8030, new byte[4])]);

    Assert.Empty(message.GetUnknownComprehensionRequiredAttributes());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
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

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryGetErrorCode_WhenErrorCodeAttributePresent_DecodesClassAndNumber()
  {
    var message = BuildErrorResponse([StunAttribute.ErrorCode(487, "Role Conflict")]);

    Assert.True(message.TryGetErrorCode(out var errorCode));
    Assert.Equal(487, errorCode?.Code);
    Assert.Equal("Role Conflict", errorCode?.ReasonPhrase);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_AndTryGetEndpoint_DecodeTheTurnAllocateSuccessResponse()
  {
    // RFC 8656 section 7.3: the relayed address, the lifetime, and the mapped address of a
    // successful Allocate. XOR-PEER-ADDRESS and XOR-RELAYED-ADDRESS use the XOR encoding of
    // XOR-MAPPED-ADDRESS.
    var transactionId = new byte[12];
    var relayedAddress = new IPEndPoint(IPAddress.Parse("198.51.100.5"), 32700);
    var mappedAddress = new IPEndPoint(IPAddress.Parse("203.0.113.7"), 49152);
    var response = new StunMessage(
        StunMessageType.AllocateSuccessResponse,
        transactionId,
        [
          StunAddress.CreateXorAddress(StunAttributeType.XorRelayedAddress, relayedAddress, transactionId),
          StunAddress.CreateXorAddress(StunAttributeType.XorMappedAddress, mappedAddress, transactionId),
          StunAttribute.Create(StunAttributeType.Lifetime, 3600u),
        ]);

    Assert.True(StunMessage.TryParse(response.Write(), out var parsed, out var error), error);
    Assert.Equal(relayedAddress, parsed.TryGetEndpoint(StunAttributeType.XorRelayedAddress, out var relayed) ? relayed : null);
    Assert.Equal(mappedAddress, parsed.TryGetEndpoint(StunAttributeType.XorMappedAddress, out var mapped) ? mapped : null);
    Assert.True(parsed.TryGetUInt32(StunAttributeType.Lifetime, out var lifetime));
    Assert.Equal(3600u, lifetime);
    Assert.False(parsed.TryGetEndpoint(StunAttributeType.XorPeerAddress, out var absent));
    Assert.Null(absent);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_AndTryGetEndpoint_DecodeXorPeerAddressOfASendIndication()
  {
    var transactionId = new byte[12];
    var peer = new IPEndPoint(IPAddress.Parse("192.0.2.44"), 51820);
    var indication = new StunMessage(
        StunMessageType.SendIndication,
        transactionId,
        [StunAttribute.XorPeerAddress(peer, transactionId), StunAttribute.Create(StunAttributeType.Data, new byte[] { 1, 2, 3 })]);

    Assert.True(StunMessage.TryParse(indication.Write(), out var parsed, out var error), error);
    Assert.True(parsed.IsIndication);
    Assert.Equal(peer, parsed.TryGetEndpoint(StunAttributeType.XorPeerAddress, out var decoded) ? decoded : null);
    Assert.True(parsed.TryGetRaw(StunAttributeType.Data, out var data));
    Assert.Equal(new byte[] { 1, 2, 3 }, data.ToArray());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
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

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_Rfc5769Ipv6ResponseWithPassword_DecodesMappedAddress()
  {
    Assert.True(TryParse(_rfc5769Ipv6Response, "VOkJxbRl1RmTxUk/WvJxBt", true, out var message, out _));

    Assert.True(message!.TryGetEndpoint(StunAttributeType.XorMappedAddress, out var endpoint));
    Assert.Equal(new IPEndPoint(IPAddress.Parse("2001:db8:1234:5678:11:2233:4455:6677"), 32853), endpoint);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_Rfc5769RequestWithoutPassword_FailsBecauseIntegrityUnverifiable()
  {
    Assert.False(TryParse(_rfc5769Request, (string?)null, false, out _, out var error));
    Assert.NotNull(error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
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

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenAttributeDuplicated_ProcessesTheFirstOccurrence()
  {
    // Any attribute type may appear more than once; only the first occurrence is processed.
    // RFC 8489 section 14.
    var message = BuildRequest([
      StunAttribute.Create(StunAttributeType.Username, "remote:local"),
      StunAttribute.Create(StunAttributeType.Username, "remote:other"),
    ]);

    Assert.True(TryParse(message.Write(), (string?)null, false, out var parsed, out _));
    Assert.True(parsed!.TryGetAttribute(StunAttributeType.Username, out var username));
    Assert.Equal("remote:local"u8.ToArray(), username!.PaddedValue[..username.Length].ToArray());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenAttributeFollowsFingerprint_Fails()
  {
    // RFC 8489 section 14.7: when present, FINGERPRINT MUST be the last attribute.
    var message = BuildResponse([SoftwareAttribute("test vector", 0x20)]);
    var signed = message.WriteSigned(IceRequestPassword, StunIntegrityAlgorithm.Sha1);
    var withTrailing = AppendAttributeTail(signed, StunAttribute.Create(StunAttributeType.Software, "trailing"));

    Assert.False(TryParse(withTrailing, IceRequestPassword, false, out _, out var error));
    Assert.Contains("must be the last attribute", error, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenAttributeFollowsIntegrity_IsIgnored()
  {
    // Attributes that follow MESSAGE-INTEGRITY, except MESSAGE-INTEGRITY-SHA256 and
    // FINGERPRINT, MUST be ignored. RFC 8489 section 9. A forged trailing XOR-MAPPED-ADDRESS
    // therefore must not reach the caller.
    var message = BuildResponse([SoftwareAttribute("test vector", 0x20)]);
    var signed = message.WriteSigned(IceRequestPassword, StunIntegrityAlgorithm.Sha1, includeFingerprint: false);
    var forged = AppendAttributeTail(
        signed,
        StunAttribute.XorMappedAddress(new IPEndPoint(IPAddress.Parse("10.0.0.1"), 3478), _responseTransactionId));

    Assert.True(TryParse(forged, IceRequestPassword, true, out var parsed, out _));

    Assert.Equal(2, parsed!.Attributes.Count);
    Assert.False(parsed.TryGetEndpoint(StunAttributeType.XorMappedAddress, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenAttributeLengthNotMultipleOfFour_ParsesAndIgnoresPadding()
  {
    // The Length field is the value length prior to padding, so 11 is legal; only the padded span
    // is consumed and the receiver ignores the pad byte. RFC 8489 section 8.
    var message = BuildRequest([SoftwareAttribute("test vector", 0xAB)]);

    Assert.True(TryParse(message.Write(), out var parsed, out _));
    Assert.True(parsed!.TryGetString(StunAttributeType.Software, out var software));
    Assert.Equal("test vector", software);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenAttributeTruncated_Fails()
  {
    var data = _rfc5769Ipv4Response.ToArray();
    data[^5] = 0x0C;

    Assert.False(TryParse(data, out _, out var error));
    Assert.Contains("extends past", error, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenBothIntegrityAttributesPresentAndSha256IsBroken_Fails()
  {
    Assert.False(TryParse(BuildDualIntegrityResponse(false, true), IceRequestPassword, true, out _, out var error));
    Assert.Contains("MESSAGE-INTEGRITY-SHA256", error, StringComparison.Ordinal);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData(true, true)]
  [InlineData(true, false)]
  public void TryParse_WhenBothIntegrityAttributesPresent_ValidatesSha256Alone(bool sha256Valid, bool sha1Valid)
  {
    // RFC 8489 section 9.1.3 uses only MESSAGE-INTEGRITY-SHA256 when it is present, so a stale
    // MESSAGE-INTEGRITY beside a valid SHA256 must not reject the message.
    Assert.True(TryParse(BuildDualIntegrityResponse(sha256Valid, sha1Valid), IceRequestPassword, true, out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenFingerprintAttributeLengthWrong_Fails()
  {
    var data = _rfc5769Ipv4Response.ToArray();
    data[^5] = 0x00;

    Assert.False(TryParse(data, IceRequestPassword, false, out _, out var error));
    Assert.Contains("4-byte", error, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenFirstTwoBitsSet_Fails()
  {
    var data = _rfc5769Ipv4Response.ToArray();
    data[0] = 0xC1;

    Assert.False(TryParse(data, out _, out var error));
    Assert.Equal("The first two bits of a STUN message must be zero. RFC 8489 section 5.", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenIntegrityPresentWithoutPassword_Fails()
  {
    Assert.False(TryParse(_rfc5769Ipv4Response, (string?)null, false, out _, out var error));
    Assert.Contains("password", error, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenIntegrityRequiredButAbsent_Fails()
  {
    var data = BuildResponse([StunAttribute.Create(StunAttributeType.XorMappedAddress, new byte[8])]).Write();

    Assert.False(TryParse(data, "any", true, out _, out var error));
    Assert.Contains("9.1.3", error, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenMagicCookieWrong_Fails()
  {
    var data = _rfc5769Ipv4Response.ToArray();
    data[7] = 0x43;

    Assert.False(TryParse(data, out _, out var error));
    Assert.Contains("magic cookie", error, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenMessageLengthFieldMismatch_Fails()
  {
    var data = _rfc5769Ipv4Response.ToArray();
    data[3] = 0x40;

    Assert.False(TryParse(data, out _, out var error));
    Assert.Contains("datagram size", error, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenResponseCarriesUsername_Fails()
  {
    var message = BuildResponse([StunAttribute.Create(StunAttributeType.Username, "remote:local")]);

    Assert.False(TryParse(message.Write(), (string?)null, false, out _, out var error));
    Assert.Contains("USERNAME", error, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenTamperedIpv4ResponsePayload_FailsIntegrity()
  {
    var data = _rfc5769Ipv4Response.ToArray();
    data[2 + 20 + 4] ^= 0x01;

    Assert.False(TryParse(data, "VOkJxbRl1RmTxUk/WvJxBt", false, out _, out var error));
    Assert.NotNull(error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenTheTypeNamesAMethodOrClassThatIsNotDefined_Fails()
  {
    var data = _rfc5769Ipv4Response.ToArray();
    data[1] = 0x06;

    Assert.False(TryParse(data, out _, out var error));
    Assert.Contains("does not define", error, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenTruncatedBelowHeader_Fails()
  {
    Assert.False(TryParse(_rfc5769Ipv4Response[..10], out _, out var error));
    Assert.Contains("20-byte header", error, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void WriteSigned_Rfc5769Ipv4Response_AttributeOrderReproducesVectorBytes()
  {
    var message = BuildResponse([
      SoftwareAttribute("test vector", 0x20),
      StunAttribute.XorMappedAddress(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 32853), _responseTransactionId),
    ]);

    Assert.Equal(_rfc5769Ipv4Response, message.WriteSigned("VOkJxbRl1RmTxUk/WvJxBt", StunIntegrityAlgorithm.Sha1));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void WriteSigned_Rfc5769Ipv6Response_AttributeOrderReproducesVectorBytes()
  {
    var message = BuildResponse([
      SoftwareAttribute("test vector", 0x20),
      StunAttribute.XorMappedAddress(new IPEndPoint(IPAddress.Parse("2001:db8:1234:5678:11:2233:4455:6677"), 32853), _responseTransactionId),
    ]);

    Assert.Equal(_rfc5769Ipv6Response, message.WriteSigned("VOkJxbRl1RmTxUk/WvJxBt", StunIntegrityAlgorithm.Sha1));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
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

  [OptInFact("ControlR_RunWebRtcTests")]
  public void WriteSigned_Sha1AndSha256_CarriesBothAttributesInOrderAndAuthenticates()
  {
    // RFC 8489 section 9.1.2 requires both attributes on a request when no external mechanism
    // has narrowed the algorithm, with MESSAGE-INTEGRITY ahead of MESSAGE-INTEGRITY-SHA256.
    var message = BuildRequest([StunAttribute.Create(StunAttributeType.Username, "remote:local")]);

    var signed = message.WriteSigned("passw0rd", StunIntegrityAlgorithm.Sha1AndSha256);
    Assert.True(StunMessage.TryParse(signed, "passw0rd", true, out var parsed, out _));
    Assert.True(parsed.Contains(StunAttributeType.MessageIntegrity));
    Assert.True(parsed.Contains(StunAttributeType.MessageIntegritySha256));

    var order = new List<ushort>();
    var offset = 20;
    while (offset < signed.Length)
    {
      var type = BinaryPrimitives.ReadUInt16BigEndian(signed.AsSpan(offset));
      var length = BinaryPrimitives.ReadUInt16BigEndian(signed.AsSpan(offset + 2));
      order.Add(type);
      offset += 4 + ((length + 3) / 4) * 4;
    }

    Assert.Equal(
        [StunAttributeType.Username, StunAttributeType.MessageIntegrity, StunAttributeType.MessageIntegritySha256, StunAttributeType.Fingerprint],
        order);

    var tampered = message.WriteSigned("passw0rd", StunIntegrityAlgorithm.Sha1AndSha256, includeFingerprint: false);
    tampered[24] ^= 0x01;
    Assert.False(StunMessage.TryParse(tampered, "passw0rd", true, out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void WriteSigned_Sha256RoundTrip_VerifiesAndTamperingFails()
  {
    var message = BuildRequest([StunAttribute.Create(StunAttributeType.Username, "remote:local")]);

    var signed = message.WriteSigned("passw0rd", StunIntegrityAlgorithm.Sha256);
    Assert.True(StunMessage.TryParse(signed, "passw0rd", true, out _, out _));

    var tampered = signed.ToArray();
    tampered[24] ^= 0x01;
    Assert.False(StunMessage.TryParse(tampered, "passw0rd", true, out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void WriteSigned_WhenMessageAlreadyCarriesIntegrity_ThrowsInvalidOperationException()
  {
    var message = BuildRequest([StunAttribute.Create(StunAttributeType.MessageIntegrity, new byte[20])]);

    Assert.Throws<InvalidOperationException>(() => message.WriteSigned("passw0rd", StunIntegrityAlgorithm.Sha1));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void WriteWithFingerprint_AppendsAValidFingerprintWithoutIntegrity()
  {
    // The keepalive Binding indication of RFC 8445 section 11: no authentication, fingerprint
    // for demultiplexing.
    var message = new StunMessage(StunMessageType.BindingIndication, StunMessage.GenerateTransactionId(), []);

    var bytes = message.WriteWithFingerprint();

    Assert.True(StunMessage.TryParse(bytes, out var parsed, out _));
    Assert.True(parsed!.IsIndication);
    Assert.True(parsed.Contains(StunAttributeType.Fingerprint));
    bytes[^1] ^= 0xFF;
    Assert.False(StunMessage.TryParse(bytes, out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void WriteWithFingerprint_WhenFingerprintAlreadyPresent_ThrowsInvalidOperationException()
  {
    var message = new StunMessage(StunMessageType.BindingIndication, StunMessage.GenerateTransactionId(), [StunAttribute.Create(StunAttributeType.Fingerprint, 0u)]);

    Assert.Throws<InvalidOperationException>(message.WriteWithFingerprint);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Write_ThenTryParse_PreservesAttributes()
  {
    var message = BuildErrorResponse([StunAttribute.ErrorCode(487, "Role Conflict"), StunAttribute.Create(StunAttributeType.UnknownAttributes, new byte[] { 0x00, 0x2E, 0x00, 0x00 })]);

    Assert.True(StunMessage.TryParse(message.Write(), out var parsed, out _));

    Assert.True(parsed!.TryGetErrorCode(out var errorCode));
    Assert.Equal(new StunErrorCode(487, "Role Conflict"), errorCode);
    Assert.True(parsed.TryGetAttribute(StunAttributeType.UnknownAttributes, out var unknown));
    Assert.Equal(4, unknown!.Length);
  }

  private static byte[] AppendAttributeTail(byte[] message, StunAttribute attribute)
  {
    var bytes = new byte[message.Length + 4 + attribute.PaddedValue.Length];
    message.CopyTo(bytes, 0);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(message.Length), attribute.Type);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(message.Length + 2), (ushort)attribute.Length);
    attribute.PaddedValue.Span.CopyTo(bytes.AsSpan(message.Length + 4));
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)(bytes.Length - 20));
    return bytes;
  }

  private static byte[] BuildDualIntegrityResponse(bool sha256Valid, bool sha1Valid)
  {
    // Layout: header at 0, SOFTWARE at 20, MESSAGE-INTEGRITY-SHA256 at 28, MESSAGE-INTEGRITY
    // at 64, FINGERPRINT at 88. Each HMAC covers the prefix with the header length set to the
    // end of its own attribute. RFC 8489 sections 14.5 through 14.7.
    const int SoftwareOffset = 20;
    const int Sha256Offset = 28;
    const int Sha1Offset = 64;
    const int FingerprintOffset = 88;
    var bytes = new byte[96];
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0), (ushort)StunMessageType.BindingSuccessResponse);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), 0x2112A442);
    _responseTransactionId.CopyTo(bytes, 8);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(SoftwareOffset), StunAttributeType.Software);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(SoftwareOffset + 2), 4);
    "dual"u8.CopyTo(bytes.AsSpan(SoftwareOffset + 4));
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(Sha256Offset), StunAttributeType.MessageIntegritySha256);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(Sha256Offset + 2), 32);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(Sha1Offset), StunAttributeType.MessageIntegrity);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(Sha1Offset + 2), 20);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(FingerprintOffset), StunAttributeType.Fingerprint);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(FingerprintOffset + 2), 4);

    var key = Encoding.UTF8.GetBytes(IceRequestPassword);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)(Sha256Offset + 4 + 32 - 20));
    var mac256 = HMACSHA256.HashData(key, bytes.AsSpan(0, Sha256Offset));
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)(Sha1Offset + 4 + 20 - 20));
    var mac1 = HMACSHA1.HashData(key, bytes.AsSpan(0, Sha1Offset));
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), 76);

    if (sha256Valid)
    {
      mac256.CopyTo(bytes, Sha256Offset + 4);
    }
    else
    {
      bytes.AsSpan(Sha256Offset + 4, 32).Fill(0x11);
    }

    if (sha1Valid)
    {
      mac1.CopyTo(bytes, Sha1Offset + 4);
    }
    else
    {
      bytes.AsSpan(Sha1Offset + 4, 20).Fill(0x22);
    }

    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(FingerprintOffset + 4), Crc32(bytes.AsSpan(0, FingerprintOffset)) ^ 0x5354554e);
    return bytes;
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

  private static uint Crc32(ReadOnlySpan<byte> data)
  {
    // ITU V.42 reflected polynomial from RFC 8489 section 14.7.
    var crc = 0xFFFFFFFFu;
    foreach (var current in data)
    {
      crc ^= current;
      for (var bit = 0; bit < 8; bit++)
      {
        crc = (crc >> 1) ^ (0xEDB88320u & (uint)(-(crc & 1)));
      }
    }

    return crc ^ 0xFFFFFFFFu;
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
