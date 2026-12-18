namespace ControlR.WebRtc.Sctp;

// Serial number arithmetic for the 16 bit stream sequence numbers of RFC 9260 section 6.5.
internal static class SctpStreamSequence
{
  public static bool IsGreater(ushort first, ushort second)
  {
    return first != second && IsLessOrEqual(second, first);
  }

  public static bool IsLessOrEqual(ushort first, ushort second)
  {
    return (ushort)(second - first) < 0x8000;
  }
}
