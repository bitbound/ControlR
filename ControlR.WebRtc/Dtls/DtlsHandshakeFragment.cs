namespace ControlR.WebRtc.Dtls;

// One handshake fragment of RFC 6347 section 4.2.2. Body holds this fragment's bytes only.
internal readonly struct DtlsHandshakeFragment
{
  public DtlsHandshakeFragment(DtlsHandshakeType type, int length, ushort messageSequence, int fragmentOffset, ReadOnlyMemory<byte> body, ulong recordSequence)
  {
    Type = type;
    Length = length;
    MessageSequence = messageSequence;
    FragmentOffset = fragmentOffset;
    Body = body;
    RecordSequence = recordSequence;
  }

  public ReadOnlyMemory<byte> Body { get; }
  public int FragmentOffset { get; }

  // Length of the whole message, which every fragment of it repeats.
  public int Length { get; }
  public ushort MessageSequence { get; }

  // The record that carried this fragment. RFC 6347 section 4.2.1 makes the server's stateless
  // replies reuse the sequence number of the record that carried the ClientHello.
  public ulong RecordSequence { get; }
  public DtlsHandshakeType Type { get; }
}
