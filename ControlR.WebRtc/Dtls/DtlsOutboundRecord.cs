namespace ControlR.WebRtc.Dtls;

// One record of a handshake flight in plaintext. The transport assigns record sequence numbers
// and applies protection each time the flight goes out, so a retransmission never repeats a
// record or an AEAD nonce.
internal readonly record struct DtlsOutboundRecord(DtlsContentType Type, ushort Epoch, ReadOnlyMemory<byte> Payload);
