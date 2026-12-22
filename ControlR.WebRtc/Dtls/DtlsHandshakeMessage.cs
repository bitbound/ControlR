namespace ControlR.WebRtc.Dtls;

// A handshake message reassembled from its fragments. Body holds the whole message.
internal readonly struct DtlsHandshakeMessage
{
  public DtlsHandshakeMessage(DtlsHandshakeType type, ushort messageSequence, ReadOnlyMemory<byte> body, ulong recordSequence)
  {
    Type = type;
    MessageSequence = messageSequence;
    Body = body;
    RecordSequence = recordSequence;
  }

  public ReadOnlyMemory<byte> Body { get; }
  public ushort MessageSequence { get; }

  // The sequence number of the record that carried the first fragment received for this message.
  public ulong RecordSequence { get; }
  public DtlsHandshakeType Type { get; }
}
