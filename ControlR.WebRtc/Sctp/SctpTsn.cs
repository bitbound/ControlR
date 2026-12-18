namespace ControlR.WebRtc.Sctp;

// Serial number arithmetic for the 32 bit transmission sequence numbers of RFC 9260 section 6.5.
internal static class SctpTsn
{
  public static uint Add(uint tsn, uint delta)
  {
    return unchecked(tsn + delta);
  }

  // The distance from the first to the second TSN, which is negative when the second is behind.
  public static int Compare(uint first, uint second)
  {
    return unchecked((int)(first - second));
  }

  public static bool IsGreater(uint first, uint second)
  {
    return Compare(first, second) > 0;
  }

  public static bool IsGreaterOrEqual(uint first, uint second)
  {
    return Compare(first, second) >= 0;
  }

  public static bool IsLess(uint first, uint second)
  {
    return Compare(first, second) < 0;
  }

  public static bool IsLessOrEqual(uint first, uint second)
  {
    return Compare(first, second) <= 0;
  }
}
