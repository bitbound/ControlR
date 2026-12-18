namespace ControlR.WebRtc.Stun;

// The Binding method of RFC 8489 and the TURN methods of RFC 8656 section 17. The class sits in
// the 0x0110 bits of the message type and the method in the remaining bits, per RFC 8489
// section 5. Send and Data exist as indications only.
public enum StunMessageType : ushort
{
  BindingRequest = 0x0001,
  BindingIndication = 0x0011,
  BindingSuccessResponse = 0x0101,
  BindingErrorResponse = 0x0111,
  AllocateRequest = 0x0003,
  AllocateSuccessResponse = 0x0103,
  AllocateErrorResponse = 0x0113,
  RefreshRequest = 0x0004,
  RefreshSuccessResponse = 0x0104,
  RefreshErrorResponse = 0x0114,
  SendIndication = 0x0016,
  DataIndication = 0x0017,
  CreatePermissionRequest = 0x0008,
  CreatePermissionSuccessResponse = 0x0108,
  CreatePermissionErrorResponse = 0x0118,
  ChannelBindRequest = 0x0009,
  ChannelBindSuccessResponse = 0x0109,
  ChannelBindErrorResponse = 0x0119,
}
