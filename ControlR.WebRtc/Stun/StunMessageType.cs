namespace ControlR.WebRtc.Stun;

// Only the Binding method is defined by RFC 8489. The class sits in the 0x0110 bits of the
// message type and the method in the remaining bits, per RFC 8489 section 5.
public enum StunMessageType : ushort
{
  BindingRequest = 0x0001,
  BindingIndication = 0x0011,
  BindingSuccessResponse = 0x0101,
  BindingErrorResponse = 0x0111,
}
