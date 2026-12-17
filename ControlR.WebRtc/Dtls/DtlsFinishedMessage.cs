namespace ControlR.WebRtc.Dtls;

// The Finished message of RFC 5246 section 7.4.9, which carries only the verify data.
internal static class DtlsFinishedMessage
{
  // RFC 5246 section 7.4.9 fixes verify_data at 12 bytes for every cipher suite this stack uses.
  public const int VerifyDataLength = 12;

  public static byte[] Encode(ReadOnlySpan<byte> verifyData)
  {
    return verifyData.ToArray();
  }

  public static bool TryParse(ReadOnlySpan<byte> body, out ReadOnlySpan<byte> verifyData)
  {
    verifyData = [];
    if (body.Length != VerifyDataLength)
    {
      return false;
    }

    verifyData = body;
    return true;
  }
}
