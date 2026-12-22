namespace ControlR.WebRtc.Dtls;

// An Alert message of RFC 5246 section 7.2 as DTLS carries it.
internal readonly record struct DtlsAlert(DtlsAlertLevel Level, DtlsAlertDescription Description)
{
  public static readonly DtlsAlert CloseNotify = new(DtlsAlertLevel.Warning, DtlsAlertDescription.CloseNotify);

  // RFC 5246 defines only warning(1) and fatal(2); an unrecognized level is treated as fatal.
  public bool IsFatal => Level != DtlsAlertLevel.Warning;

  public byte[] Encode()
  {
    return [(byte)Level, (byte)Description];
  }

  public static bool TryParse(ReadOnlySpan<byte> payload, out DtlsAlert alert)
  {
    alert = default;
    if (payload.Length != 2)
    {
      return false;
    }

    alert = new DtlsAlert((DtlsAlertLevel)payload[0], (DtlsAlertDescription)payload[1]);
    return true;
  }
}
