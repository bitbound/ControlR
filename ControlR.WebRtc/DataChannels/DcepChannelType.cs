namespace ControlR.WebRtc.DataChannels;

// RFC 8832 section 8.2.2 assigns the channel types. The high bit marks unordered delivery, and the
// two partial reliability kinds need PR-SCTP.
internal enum DcepChannelType : byte
{
  Reliable = 0x00,
  PartialReliableRexmit = 0x01,
  PartialReliableTimed = 0x02,
  ReliableUnordered = 0x80,
  PartialReliableRexmitUnordered = 0x81,
  PartialReliableTimedUnordered = 0x82,
}
