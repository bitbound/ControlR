namespace ControlR.WebRtc.Turn;

// The authority of a `turn:` or `turns:` URL, per RFC 7064 and RFC 7065. Credentials are not part
// of the URL, so callers carry them beside the parsed value.
public sealed record TurnServerUrl(string Host, int Port, bool UsesTls, bool UsesTcp)
{
  public const int DefaultPort = 3478;
  public const int DefaultTlsPort = 5349;

  public static bool TryParse(string? url, out TurnServerUrl? parsed)
  {
    parsed = null;

    if (string.IsNullOrEmpty(url))
    {
      return false;
    }

    var schemeEnd = url.IndexOf(':');
    if (schemeEnd <= 0)
    {
      return false;
    }

    var scheme = url.AsSpan(0, schemeEnd);
    bool usesTls;
    if (scheme.Equals("turn", StringComparison.Ordinal))
    {
      usesTls = false;
    }
    else if (scheme.Equals("turns", StringComparison.Ordinal))
    {
      usesTls = true;
    }
    else
    {
      return false;
    }

    var rest = url.AsSpan(schemeEnd + 1);
    var queryStart = rest.IndexOf('?');
    var authority = queryStart < 0 ? rest : rest[..queryStart];
    var usesTcp = false;

    if (queryStart >= 0)
    {
      var query = rest[(queryStart + 1)..];
      if (!query.Equals("transport=tcp", StringComparison.Ordinal) && !query.Equals("transport=udp", StringComparison.Ordinal))
      {
        return false;
      }

      usesTcp = query.Equals("transport=tcp", StringComparison.Ordinal);
    }

    if (authority.Length == 0 || authority.IndexOf('@') >= 0)
    {
      return false;
    }

    string host;
    var port = usesTls ? DefaultTlsPort : DefaultPort;

    if (authority[0] == '[')
    {
      var close = authority.IndexOf(']');
      if (close < 0)
      {
        return false;
      }

      host = authority[1..close].ToString();
      var afterBracket = authority[(close + 1)..];
      if (afterBracket.Length > 0 && (afterBracket[0] != ':' || !TryPort(afterBracket[1..], out port)))
      {
        return false;
      }
    }
    else
    {
      var portStart = authority.IndexOf(':');
      if (portStart < 0)
      {
        host = authority.ToString();
      }
      else
      {
        host = authority[..portStart].ToString();
        if (!TryPort(authority[(portStart + 1)..], out port))
        {
          return false;
        }
      }
    }

    if (host.Length == 0 || host.IndexOf(' ') >= 0)
    {
      return false;
    }

    parsed = new TurnServerUrl(host, port, usesTls, usesTcp);
    return true;
  }

  private static bool TryPort(ReadOnlySpan<char> value, out int port)
  {
    port = 0;
    if (value.Length == 0 || value.Length > 5)
    {
      return false;
    }

    foreach (var c in value)
    {
      if (!char.IsAsciiDigit(c))
      {
        return false;
      }
    }

    return int.TryParse(value, out port) && port is > 0 and <= ushort.MaxValue;
  }
}
