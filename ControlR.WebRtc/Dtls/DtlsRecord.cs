namespace ControlR.WebRtc.Dtls;

// One record of RFC 6347 section 4.1 as it appears on the wire.
internal readonly struct DtlsRecord
{
  public DtlsRecord(DtlsContentType type, ushort version, ushort epoch, ulong sequenceNumber, ReadOnlyMemory<byte> fragment)
  {
    Type = type;
    Version = version;
    Epoch = epoch;
    SequenceNumber = sequenceNumber;
    Fragment = fragment;
  }

  // RFC 6347 section 4.1.2.1 has the AEAD cover the epoch followed by the record sequence number.
  public ulong AuthenticationSequence => ((ulong)Epoch << 48) | SequenceNumber;
  public ushort Epoch { get; }
  public ReadOnlyMemory<byte> Fragment { get; }
  public ulong SequenceNumber { get; }
  public DtlsContentType Type { get; }

  // The version the record header carries. RFC 6347 section 4.2.1 lets a peer label a HelloVerifyRequest DTLS 1.0,
  // and OpenSSL labels its ClientHello that way too.
  public ushort Version { get; }
}
