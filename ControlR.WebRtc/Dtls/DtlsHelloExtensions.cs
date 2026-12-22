using System.Buffers.Binary;

namespace ControlR.WebRtc.Dtls;

internal static class DtlsHelloExtensions
{

  // The extensions every ClientHello of this stack carries. RFC 8827 section 6.5 fixes the
  // suite to ECDHE_ECDSA with AES-128-GCM and the curve to P-256, so the lists name only those.
  public static IReadOnlyList<DtlsExtension> ClientHello()
  {
    return
    [
      new DtlsExtension(DtlsExtensionType.SupportedGroups, new byte[] { 0x00, 0x02, 0x00, 0x17 }),
      new DtlsExtension(DtlsExtensionType.EcPointFormats, new byte[] { 0x01, 0x00 }),
      new DtlsExtension(DtlsExtensionType.SignatureAlgorithms, new byte[] { 0x00, 0x02, 0x04, 0x03 }),
      new DtlsExtension(DtlsExtensionType.ExtendedMasterSecret, ReadOnlyMemory<byte>.Empty),
      new DtlsExtension(DtlsExtensionType.RenegotiationInfo, new byte[] { 0x00 }),
    ];
  }

  // A ClientHello or ServerHello carrying the same extension twice is malformed.
  public static bool ContainsDuplicate(IReadOnlyList<DtlsExtension> extensions)
  {
    for (var i = 0; i < extensions.Count; i++)
    {
      for (var j = i + 1; j < extensions.Count; j++)
      {
        if (extensions[i].Type == extensions[j].Type)
        {
          return true;
        }
      }
    }

    return false;
  }

  // Whether the signature_algorithms extension of RFC 5246 section 7.4.1.4.1 lists the scheme.
  public static bool ListsScheme(IReadOnlyList<DtlsExtension> extensions, DtlsSignatureScheme scheme)
  {
    if (!TryGet(extensions, DtlsExtensionType.SignatureAlgorithms, out var extension))
    {
      return false;
    }

    var data = extension.Data.Span;
    if (data.Length < 2 || data.Length % 2 != 0 || BinaryPrimitives.ReadUInt16BigEndian(data) != data.Length - 2)
    {
      return false;
    }

    for (var i = 2; i < data.Length; i += 2)
    {
      if (data[i] == scheme.Hash && data[i + 1] == scheme.Signature)
      {
        return true;
      }
    }

    return false;
  }

  // Whether a vector-of-uint16 extension such as supported_groups lists the value.
  public static bool ListsUInt16(IReadOnlyList<DtlsExtension> extensions, DtlsExtensionType type, ushort value)
  {
    if (!TryGet(extensions, type, out var extension))
    {
      return false;
    }

    var data = extension.Data.Span;
    if (data.Length < 2 || data.Length % 2 != 0 || BinaryPrimitives.ReadUInt16BigEndian(data) != data.Length - 2)
    {
      return false;
    }

    for (var i = 2; i < data.Length; i += 2)
    {
      if (BinaryPrimitives.ReadUInt16BigEndian(data[i..]) == value)
      {
        return true;
      }
    }

    return false;
  }

  // Whether a vector-of-uint8 extension such as ec_point_formats lists the value.
  public static bool ListsUInt8(IReadOnlyList<DtlsExtension> extensions, DtlsExtensionType type, byte value)
  {
    if (!TryGet(extensions, type, out var extension))
    {
      return false;
    }

    var data = extension.Data.Span;
    if (data.Length < 1 || data[0] != data.Length - 1)
    {
      return false;
    }

    return data[1..].IndexOf(value) >= 0;
  }

  // RFC 5246 section 7.4.1.4 lays the extension block out as a uint16 length followed by extensions.
  // A null result means the block is corrupt; an empty list means none were present.
  public static IReadOnlyList<DtlsExtension>? Parse(ref DtlsByteReader reader)
  {
    var extensions = new List<DtlsExtension>();
    if (reader.IsEmpty)
    {
      return extensions;
    }

    if (!reader.TryReadVector16(out var block))
    {
      return null;
    }

    var blockReader = new DtlsByteReader(block);
    while (!blockReader.IsEmpty)
    {
      if (!blockReader.TryReadUInt16(out var type) || !blockReader.TryReadVector16(out var data))
      {
        return null;
      }

      extensions.Add(new DtlsExtension((DtlsExtensionType)type, data.ToArray()));
    }

    return extensions;
  }

  public static bool TryGet(IReadOnlyList<DtlsExtension> extensions, DtlsExtensionType type, out DtlsExtension match)
  {
    foreach (var extension in extensions)
    {
      if (extension.Type == type)
      {
        match = extension;
        return true;
      }
    }

    match = default;
    return false;
  }

  // Encodes an extension list as the extension block of RFC 5246 section 7.4.1.4.
  public static void Write(ref DtlsByteWriter writer, IReadOnlyList<DtlsExtension> extensions)
  {
    var length = 0;
    foreach (var extension in extensions)
    {
      length += 4 + extension.Data.Length;
    }

    writer.WriteUInt16((ushort)length);
    foreach (var extension in extensions)
    {
      writer.WriteUInt16((ushort)extension.Type);
      writer.WriteVector16(extension.Data.Span);
    }
  }
}
