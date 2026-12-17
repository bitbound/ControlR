namespace ControlR.WebRtc.Dtls;

// An Alert message of RFC 5246 section 7.2 as DTLS carries it.
internal readonly record struct DtlsAlert(DtlsAlertLevel Level, DtlsAlertDescription Description)
{
  public static readonly DtlsAlert CloseNotify = new(DtlsAlertLevel.Warning, DtlsAlertDescription.CloseNotify);
  public static readonly DtlsAlert NoRenegotiation = new(DtlsAlertLevel.Warning, DtlsAlertDescription.NoRenegotiation);

  public bool IsFatal => Level == DtlsAlertLevel.Fatal;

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
