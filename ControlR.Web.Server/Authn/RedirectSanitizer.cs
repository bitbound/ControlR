namespace ControlR.Web.Server.Authn;

internal static class RedirectSanitizer
{
  // Browsers and Uri resolution both drop leading control characters and whitespace before they read
  // a URL, so a slash spelling can hide behind them. ToBaseRelativePath also strips the base address
  // including its trailing slash, which can leave a target whose leading character is one of those.
  // They come off first, and the trimmed value is what the caller navigates to.
  public static string StripUnsafeLeadingSlashes(string uri)
  {
    var body = TrimLeadingIgnorable(uri);
    return body.StartsWith("//", StringComparison.Ordinal)
      || body.StartsWith("/\\", StringComparison.Ordinal)
      || body.StartsWith("\\", StringComparison.Ordinal)
      ? "/" + body.TrimStart('/', '\\')
      : body;
  }

  private static string TrimLeadingIgnorable(string uri)
  {
    var index = 0;
    while (index < uri.Length && (char.IsControl(uri[index]) || char.IsWhiteSpace(uri[index])))
    {
      index++;
    }

    return uri[index..];
  }
}
