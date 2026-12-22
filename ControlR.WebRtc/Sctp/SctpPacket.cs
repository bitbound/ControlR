namespace ControlR.WebRtc.Sctp;

// The common header of RFC 9260 section 3.1 with the bytes that follow it, which hold the chunks.
internal readonly struct SctpPacket
{
  public SctpPacket(ushort sourcePort, ushort destinationPort, uint verificationTag, ReadOnlyMemory<byte> chunks)
  {
    SourcePort = sourcePort;
    DestinationPort = destinationPort;
    VerificationTag = verificationTag;
    Chunks = chunks;
  }

  public ReadOnlyMemory<byte> Chunks { get; }

  public ushort DestinationPort { get; }

  public ushort SourcePort { get; }

  public uint VerificationTag { get; }
}
