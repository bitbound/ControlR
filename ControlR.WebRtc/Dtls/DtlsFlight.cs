namespace ControlR.WebRtc.Dtls;

// The records of one handshake flight of RFC 6347 section 4.2.4, which retransmit as a unit.
internal sealed class DtlsFlight
{
  private readonly int _maxFragmentLength;
  private readonly List<DtlsOutboundRecord> _records = [];

  public DtlsFlight(int maxFragmentLength)
  {
    _maxFragmentLength = maxFragmentLength;
  }

  // True while the sender awaits the peer's answer and so keeps a retransmission timer.
  public bool ExpectsReply { get; set; }

  // RFC 6347 section 4.2.1 has the server's stateless replies start at the record sequence number of the ClientHello they answer.
  public ulong? FirstRecordSequence { get; set; }
  public IReadOnlyList<DtlsOutboundRecord> Records => _records;

  // RFC 6347 section 4.2.5 puts ChangeCipherSpec in the flight of the Finished after it.
  public void AddChangeCipherSpec()
  {
    _records.Add(new DtlsOutboundRecord(DtlsContentType.ChangeCipherSpec, 0, new byte[] { 1 }));
  }

  public void AddHandshakeMessage(DtlsHandshakeType type, ushort messageSequence, ReadOnlyMemory<byte> body, bool encrypted)
  {
    var epoch = (ushort)(encrypted ? 1 : 0);
    var offset = 0;
    do
    {
      // RFC 6347 section 4.2.3 has each fragment repeat the whole message's length and message_seq.
      var count = Math.Min(_maxFragmentLength, body.Length - offset);
      var payload = new byte[DtlsHandshakeCodec.HeaderLength + count];
      DtlsHandshakeCodec.Encode(payload, type, messageSequence, offset, body.Span.Slice(offset, count), body.Length);
      _records.Add(new DtlsOutboundRecord(DtlsContentType.Handshake, epoch, payload));
      offset += count;
    }
    while (offset < body.Length);
  }
}
