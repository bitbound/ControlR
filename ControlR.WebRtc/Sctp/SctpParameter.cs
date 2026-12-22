namespace ControlR.WebRtc.Sctp;

// One type-length-value parameter of RFC 9260 section 3.2.1, without its header or padding.
internal readonly struct SctpParameter
{
  public SctpParameter(SctpParameterType type, ReadOnlyMemory<byte> value)
  {
    Type = type;
    Value = value;
  }

  public SctpParameterType Type { get; }

  public ReadOnlyMemory<byte> Value { get; }
}
