namespace ControlR.WebRtc.Sctp;

// One gap acknowledgement block of RFC 9260 section 3.3.4. Both offsets count TSNs above the
// Cumulative TSN Ack, and the block covers every TSN from Start to End inclusive.
internal readonly record struct SctpGapAckBlock(ushort Start, ushort End);
