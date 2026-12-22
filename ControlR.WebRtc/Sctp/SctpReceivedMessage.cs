namespace ControlR.WebRtc.Sctp;

// One reassembled user message, which the association hands to the layer above it.
internal readonly record struct SctpReceivedMessage(
    ushort StreamId,
    uint PayloadProtocolIdentifier,
    ReadOnlyMemory<byte> Payload);
