using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace ControlR.WebRtc.Stun;

// A STUN message of the Binding method and the TURN methods. RFC 8489 and RFC 8656.
public sealed class StunMessage
{
  internal const int HeaderLength = 20;
  internal const uint MagicCookie = 0x2112A442;
  internal const int TransactionIdLength = 12;

  private const ushort ClassBitsMask = 0x0110;
  private const uint FingerprintXor = 0x5354554e;
  private const int IntegritySha1Length = 20;
  private const int IntegritySha256Length = 32;

  private static readonly ushort[] _knownAttributes =
  [
    StunAttributeType.MappedAddress,
    StunAttributeType.Username,
    StunAttributeType.MessageIntegrity,
    StunAttributeType.ErrorCode,
    StunAttributeType.UnknownAttributes,
    StunAttributeType.Realm,
    StunAttributeType.Nonce,
    StunAttributeType.MessageIntegritySha256,
    StunAttributeType.Userhash,
    StunAttributeType.XorMappedAddress,
    StunAttributeType.Priority,
    StunAttributeType.UseCandidate,
    StunAttributeType.Software,
    StunAttributeType.Fingerprint,
    StunAttributeType.IceControlled,
    StunAttributeType.IceControlling,
    StunAttributeType.ChannelNumber,
    StunAttributeType.Lifetime,
    StunAttributeType.XorPeerAddress,
    StunAttributeType.Data,
    StunAttributeType.XorRelayedAddress,
    StunAttributeType.RequestedTransport,
  ];
  private static readonly HashSet<ushort> _knownAttributeSet = [.. _knownAttributes];

  public StunMessage(StunMessageType messageType, ReadOnlyMemory<byte> transactionId, IReadOnlyList<StunAttribute> attributes)
  {
    ArgumentNullException.ThrowIfNull(attributes);
    if (transactionId.Length != TransactionIdLength)
    {
      throw new ArgumentException("The transaction id must be 96 bits. RFC 8489 section 5.", nameof(transactionId));
    }

    if (!Enum.IsDefined(messageType))
    {
      throw new ArgumentException("The message type names a method or class this stack does not define. RFC 8489 section 5.2.", nameof(messageType));
    }

    MessageType = messageType;
    TransactionId = transactionId.ToArray();
    Attributes = [.. attributes];
  }

  public IReadOnlyList<StunAttribute> Attributes { get; }
  public bool IsErrorResponse => ((ushort)MessageType & ClassBitsMask) == 0x0110;
  public bool IsIndication => ((ushort)MessageType & ClassBitsMask) == 0x0010;
  public bool IsRequest => ((ushort)MessageType & ClassBitsMask) == 0x0000;
  public bool IsSuccessResponse => ((ushort)MessageType & ClassBitsMask) == 0x0100;
  public StunMessageType MessageType { get; }
  public ReadOnlyMemory<byte> TransactionId { get; }

  public static byte[] GenerateTransactionId()
  {
    return RandomNumberGenerator.GetBytes(TransactionIdLength);
  }

  public static bool TryParse(ReadOnlySpan<byte> data, [NotNullWhen(true)] out StunMessage? message, out string? error)
  {
    return TryParse(data, (StunCredential?)null, false, out message, out error);
  }

  public static bool TryParse(ReadOnlySpan<byte> data, string? password, bool requireMessageIntegrity, [NotNullWhen(true)] out StunMessage? message, out string? error)
  {
    return TryParse(data, password is null ? null : StunCredential.ShortTerm(password), requireMessageIntegrity, out message, out error);
  }

  // With a credential, RFC 8489 section 9.1.3 applies: MESSAGE-INTEGRITY-SHA256 alone when it
  // is present, otherwise MESSAGE-INTEGRITY, and one of the two must be present when required.
  public static bool TryParse(ReadOnlySpan<byte> data, StunCredential? credential, bool requireMessageIntegrity, [NotNullWhen(true)] out StunMessage? message, out string? error)
  {
    if (requireMessageIntegrity && credential is null)
    {
      throw new ArgumentException("Requiring message integrity needs the credential to validate it with.", nameof(credential));
    }

    message = null;
    if (data.Length < HeaderLength)
    {
      error = "A STUN message is at least the 20-byte header. RFC 8489 section 5.";
      return false;
    }

    if ((data[0] & 0xC0) != 0)
    {
      error = "The first two bits of a STUN message must be zero. RFC 8489 section 5.";
      return false;
    }

    if (BinaryPrimitives.ReadUInt32BigEndian(data[4..8]) != MagicCookie)
    {
      error = "The magic cookie is not 0x2112A442. RFC 8489 section 5.";
      return false;
    }

    var messageType = BinaryPrimitives.ReadUInt16BigEndian(data);
    if (!Enum.IsDefined(typeof(StunMessageType), messageType))
    {
      error = "The message type names a method or class this stack does not define. RFC 8489 section 5.2.";
      return false;
    }

    var bodyLength = BinaryPrimitives.ReadUInt16BigEndian(data[2..4]);
    if (bodyLength % 4 != 0)
    {
      error = "The message length must be a multiple of four. RFC 8489 section 5.";
      return false;
    }

    if (HeaderLength + bodyLength != data.Length)
    {
      error = "The message length does not match the datagram size. RFC 8489 section 5.";
      return false;
    }

    if (!TryReadAttributes(data, out var attributes, out var integrityOffset, out var integritySha256Offset, out var fingerprintOffset, out error))
    {
      return false;
    }

    if (credential is null)
    {
      if (integrityOffset >= 0 || integritySha256Offset >= 0)
      {
        error = "An integrity attribute is present but no password was supplied to validate it.";
        return false;
      }
    }
    else if (integrityOffset < 0 && integritySha256Offset < 0)
    {
      if (requireMessageIntegrity)
      {
        error = "The message carries no MESSAGE-INTEGRITY or MESSAGE-INTEGRITY-SHA256 attribute. RFC 8489 section 9.1.3.";
        return false;
      }
    }
    else if (integritySha256Offset >= 0)
    {
      if (!ValidateIntegrity(data, integritySha256Offset, IntegritySha256Length, StunAttributeType.MessageIntegritySha256, credential.Key.Span))
      {
        error = "The MESSAGE-INTEGRITY-SHA256 attribute does not match the message. RFC 8489 section 14.6.";
        return false;
      }
    }
    else
    {
      if (!ValidateIntegrity(data, integrityOffset, IntegritySha1Length, StunAttributeType.MessageIntegrity, credential.Key.Span))
      {
        error = "The MESSAGE-INTEGRITY attribute does not match the message. RFC 8489 section 14.5.";
        return false;
      }
    }

    if (((ushort)messageType & ClassBitsMask) >= 0x0100 && ContainsType(attributes, StunAttributeType.Username))
    {
      error = "A response must not contain the USERNAME attribute. RFC 8489 section 9.1.3.";
      return false;
    }

    // A request carrying an unknown comprehension-required attribute is parsed so the receiver can
    // answer it with 420 UNKNOWN-ATTRIBUTES (RFC 8489 section 6.3.1). An indication or response
    // carrying one is discarded (sections 6.3.2 through 6.3.4).
    if (((ushort)messageType & ClassBitsMask) != 0x0000)
    {
      foreach (var attribute in attributes)
      {
        if (StunAttributeType.IsComprehensionRequired(attribute.Type) && !_knownAttributeSet.Contains(attribute.Type))
        {
          error = $"The message carries the unknown comprehension-required attribute {attribute.Type}. RFC 8489 section 6.3.2.";
          return false;
        }
      }
    }

    message = new StunMessage((StunMessageType)messageType, data.Slice(8, HeaderLength - 8).ToArray(), attributes);
    return true;
  }

  public bool Contains(ushort type)
  {
    return TryGetAttribute(type, out _);
  }

  public IReadOnlyList<ushort> GetUnknownComprehensionRequiredAttributes()
  {
    return [.. Attributes.Select(static attribute => attribute.Type).Where(static type => StunAttributeType.IsComprehensionRequired(type) && !_knownAttributeSet.Contains(type)).Distinct()];
  }

  public bool TryGetAttribute(ushort type, [NotNullWhen(true)] out StunAttribute? attribute)
  {
    foreach (var candidate in Attributes)
    {
      if (candidate.Type == type)
      {
        attribute = candidate;
        return true;
      }
    }

    attribute = null;
    return false;
  }

  public bool TryGetEndpoint(ushort type, [NotNullWhen(true)] out IPEndPoint? endpoint)
  {
    if (!TryGetAttribute(type, out var attribute))
    {
      endpoint = null;
      return false;
    }

    return StunAddress.TryDecode(attribute, TransactionId.Span, StunAttributeType.IsXorEncoded(type), out endpoint);
  }

  public bool TryGetErrorCode([NotNullWhen(true)] out StunErrorCode? errorCode)
  {
    errorCode = null;
    if (!TryGetAttribute(StunAttributeType.ErrorCode, out var attribute) || attribute.Length < 4)
    {
      return false;
    }

    var value = attribute.PaddedValue.Span[..attribute.Length];
    var codeClass = value[2] & 0x07;
    var number = value[3];
    if (codeClass is < 3 or > 6 || number > 99)
    {
      return false;
    }

    errorCode = new StunErrorCode(codeClass * 100 + number, Encoding.UTF8.GetString(value[4..]));
    return true;
  }

  // The attribute value without its wire padding, which is how an attribute is echoed back
  // unchanged, the NONCE and REALM of a retry for instance.
  public bool TryGetRaw(ushort type, out ReadOnlyMemory<byte> value)
  {
    if (!TryGetAttribute(type, out var attribute))
    {
      value = default;
      return false;
    }

    value = attribute.PaddedValue[..attribute.Length];
    return true;
  }

  public bool TryGetString(ushort type, [NotNullWhen(true)] out string? value)
  {
    if (!TryGetRaw(type, out var raw))
    {
      value = null;
      return false;
    }

    value = Encoding.UTF8.GetString(raw.ToArray());
    return true;
  }

  public bool TryGetUInt32(ushort type, out uint value)
  {
    value = 0;
    if (!TryGetRaw(type, out var raw) || raw.Length != 4)
    {
      return false;
    }

    value = BinaryPrimitives.ReadUInt32BigEndian(raw.Span);
    return true;
  }

  public bool TryGetUInt64(ushort type, out ulong value)
  {
    value = 0;
    if (!TryGetRaw(type, out var raw) || raw.Length != 8)
    {
      return false;
    }

    value = BinaryPrimitives.ReadUInt64BigEndian(raw.Span);
    return true;
  }

  public byte[] Write()
  {
    var bytes = new byte[HeaderLength + AttributesLength()];
    WriteHeader(bytes, (ushort)AttributesLength());
    WriteAttributes(bytes);
    return bytes;
  }

  // Appends the integrity attributes and then FINGERPRINT, which must be last. RFC 8489 sections
  // 14.5 to 14.7 compute each HMAC over the message with the header length adjusted to the end of its own attribute.
  public byte[] WriteSigned(string password, StunIntegrityAlgorithm algorithm, bool includeFingerprint = true)
  {
    ArgumentNullException.ThrowIfNull(password);
    return WriteSigned(StunCredential.ShortTerm(password), algorithm, includeFingerprint);
  }

  public byte[] WriteSigned(StunCredential credential, StunIntegrityAlgorithm algorithm, bool includeFingerprint = true)
  {
    ArgumentNullException.ThrowIfNull(credential);
    if (Contains(StunAttributeType.MessageIntegrity) || Contains(StunAttributeType.MessageIntegritySha256) || Contains(StunAttributeType.Fingerprint))
    {
      throw new InvalidOperationException("Build the message without integrity or fingerprint attributes; this method appends them.");
    }

    var attributesEnd = HeaderLength + AttributesLength();
    // With both algorithms SHA-1 precedes SHA-256, the RFC 8489 section 9.1.2 request form.
    var sha1Offset = algorithm is StunIntegrityAlgorithm.Sha1 or StunIntegrityAlgorithm.Sha1AndSha256 ? attributesEnd : -1;
    var sha256Offset = algorithm is not (StunIntegrityAlgorithm.Sha256 or StunIntegrityAlgorithm.Sha1AndSha256)
        ? -1
        : attributesEnd + (sha1Offset >= 0 ? 4 + IntegritySha1Length : 0);
    var fingerprintOffset = Math.Max(
        sha1Offset >= 0 ? sha1Offset + 4 + IntegritySha1Length : 0,
        sha256Offset >= 0 ? sha256Offset + 4 + IntegritySha256Length : 0);
    var total = includeFingerprint ? fingerprintOffset + 8 : fingerprintOffset;

    var bytes = new byte[total];
    WriteHeader(bytes, (ushort)(total - HeaderLength));
    WriteAttributes(bytes);
    var key = credential.Key.Span;

    if (sha1Offset >= 0)
    {
      BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(sha1Offset), StunAttributeType.MessageIntegrity);
      BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(sha1Offset + 2), (ushort)IntegritySha1Length);
      BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)(sha1Offset + 4 + IntegritySha1Length - HeaderLength));
      HMACSHA1.HashData(key, bytes.AsSpan(0, sha1Offset)).AsSpan(0, IntegritySha1Length).CopyTo(bytes.AsSpan(sha1Offset + 4));
    }

    if (sha256Offset >= 0)
    {
      BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(sha256Offset), StunAttributeType.MessageIntegritySha256);
      BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(sha256Offset + 2), (ushort)IntegritySha256Length);
      BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)(sha256Offset + 4 + IntegritySha256Length - HeaderLength));
      HMACSHA256.HashData(key, bytes.AsSpan(0, sha256Offset)).CopyTo(bytes.AsSpan(sha256Offset + 4));
    }

    if (includeFingerprint)
    {
      BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)(total - HeaderLength));
      AppendFingerprintAttribute(bytes, fingerprintOffset);
    }

    return bytes;
  }

  // Writes the message with FINGERPRINT appended and no integrity attribute. The keepalive
  // Binding indication of RFC 8445 section 11 must not authenticate and should fingerprint.
  public byte[] WriteWithFingerprint()
  {
    if (Contains(StunAttributeType.Fingerprint))
    {
      throw new InvalidOperationException("Build the message without a fingerprint attribute; this method appends it.");
    }

    var fingerprintOffset = HeaderLength + AttributesLength();
    var bytes = new byte[fingerprintOffset + 8];
    WriteHeader(bytes, (ushort)(bytes.Length - HeaderLength));
    WriteAttributes(bytes);
    AppendFingerprintAttribute(bytes, fingerprintOffset);
    return bytes;
  }

  private static void AppendFingerprintAttribute(byte[] bytes, int fingerprintOffset)
  {
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(fingerprintOffset), StunAttributeType.Fingerprint);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(fingerprintOffset + 2), 4);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(fingerprintOffset + 4), Crc32(bytes.AsSpan(0, fingerprintOffset)) ^ FingerprintXor);
  }

  private static bool ContainsType(IReadOnlyList<StunAttribute> attributes, ushort type)
  {
    foreach (var attribute in attributes)
    {
      if (attribute.Type == type)
      {
        return true;
      }
    }

    return false;
  }

  private static uint Crc32(ReadOnlySpan<byte> data)
  {
    // ITU V.42, the reflected form with polynomial 0xEDB88320, per RFC 8489 section 14.7.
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

  private static bool TryReadAttributes(ReadOnlySpan<byte> data, out List<StunAttribute> attributes, out int integrityOffset, out int integritySha256Offset, out int fingerprintOffset, out string? error)
  {
    attributes = [];
    integrityOffset = -1;
    integritySha256Offset = -1;
    fingerprintOffset = -1;
    var offset = HeaderLength;
    while (offset < data.Length)
    {
      if (offset + 4 > data.Length)
      {
        error = "An attribute header is truncated. RFC 8489 section 5.";
        return false;
      }

      var type = BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
      var length = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 2)..]);
      // The length field carries the logical value length, which need not be a multiple of four
      // (the RFC 5769 vectors use 11 and 9); the value on the wire is padded up. RFC 8489 section 8.
      var paddedLength = StunAttribute.RoundUpTo4(length);
      if (offset + 4 + paddedLength > data.Length)
      {
        error = $"Attribute {type} extends past the end of the message. RFC 8489 section 5.";
        return false;
      }

      if (fingerprintOffset >= 0)
      {
        error = "The FINGERPRINT attribute must be the last attribute. RFC 8489 section 14.7.";
        return false;
      }

      var afterIntegrity = integrityOffset >= 0 || integritySha256Offset >= 0;
      if (afterIntegrity
          && type is not (StunAttributeType.MessageIntegrity or StunAttributeType.MessageIntegritySha256 or StunAttributeType.Fingerprint))
      {
        // Agents MUST ignore all attributes that follow MESSAGE-INTEGRITY except
        // MESSAGE-INTEGRITY-SHA256 and FINGERPRINT, and the same beyond MESSAGE-INTEGRITY-SHA256
        // when MESSAGE-INTEGRITY is absent. RFC 8489 section 9.
        offset += 4 + paddedLength;
        continue;
      }

      if (type == StunAttributeType.MessageIntegrity)
      {
        if (integritySha256Offset >= 0)
        {
          // Attributes beyond MESSAGE-INTEGRITY-SHA256 are ignored except FINGERPRINT, so a trailing
          // MESSAGE-INTEGRITY is not processed and never lands in the attribute list. RFC 8489 section 9.1.2.
          offset += 4 + paddedLength;
          continue;
        }

        if (length != IntegritySha1Length)
        {
          error = "MESSAGE-INTEGRITY carries a 20-byte HMAC-SHA1. RFC 8489 section 14.5.";
          return false;
        }

        if (integrityOffset >= 0)
        {
          // Only the first occurrence needs processing. RFC 8489 section 14.
          offset += 4 + paddedLength;
          continue;
        }

        integrityOffset = offset;
      }
      else if (type == StunAttributeType.MessageIntegritySha256)
      {
        if (length != IntegritySha256Length)
        {
          error = "MESSAGE-INTEGRITY-SHA256 must carry the full 32 bytes; ICE allows no truncation. RFC 8489 section 14.6.";
          return false;
        }

        if (integritySha256Offset >= 0)
        {
          offset += 4 + paddedLength;
          continue;
        }

        integritySha256Offset = offset;
      }
      else if (type == StunAttributeType.Fingerprint)
      {
        if (length != 4)
        {
          error = "FINGERPRINT carries a 4-byte value. RFC 8489 section 14.7.";
          return false;
        }

        fingerprintOffset = offset;
      }

      attributes.Add(new StunAttribute(type, length, data.Slice(offset + 4, paddedLength).ToArray()));
      offset += 4 + paddedLength;
    }

    if (fingerprintOffset >= 0)
    {
      var expected = Crc32(data[..fingerprintOffset]) ^ FingerprintXor;
      if (BinaryPrimitives.ReadUInt32BigEndian(data[(fingerprintOffset + 4)..]) != expected)
      {
        error = "The FINGERPRINT attribute does not match the message. RFC 8489 section 14.7.";
        return false;
      }
    }

    error = null;
    return true;
  }

  private static bool ValidateIntegrity(ReadOnlySpan<byte> data, int attributeOffset, int integrityLength, ushort integrityType, ReadOnlySpan<byte> key)
  {
    // RFC 8489 sections 14.5 and 14.6: the input ends before the integrity attribute and the
    // header length points to the end of that attribute, not the end of the datagram.
    var adjusted = data.ToArray();
    BinaryPrimitives.WriteUInt16BigEndian(adjusted.AsSpan(2), (ushort)(attributeOffset + 4 + integrityLength - HeaderLength));
    var mac = integrityType == StunAttributeType.MessageIntegrity
      ? HMACSHA1.HashData(key, adjusted.AsSpan(0, attributeOffset))
      : HMACSHA256.HashData(key, adjusted.AsSpan(0, attributeOffset));
    return CryptographicOperations.FixedTimeEquals(mac.AsSpan(0, integrityLength), data[(attributeOffset + 4)..(attributeOffset + 4 + integrityLength)]);
  }

  private int AttributesLength()
  {
    var length = 0;
    foreach (var attribute in Attributes)
    {
      length += 4 + attribute.PaddedValue.Length;
    }

    return length;
  }

  private void WriteAttributes(byte[] bytes)
  {
    var offset = HeaderLength;
    foreach (var attribute in Attributes)
    {
      BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(offset), attribute.Type);
      BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(offset + 2), (ushort)attribute.Length);
      attribute.PaddedValue.Span.CopyTo(bytes.AsSpan(offset + 4));
      offset += 4 + attribute.PaddedValue.Length;
    }
  }

  private void WriteHeader(byte[] bytes, ushort bodyLength)
  {
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0), (ushort)MessageType);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), bodyLength);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), MagicCookie);
    TransactionId.Span.CopyTo(bytes.AsSpan(8));
  }
}
