namespace ControlR.Web.Server.Authn;

internal static class RedirectSanitizer
{
  // "//host/path" passes the relative-URI check and would send the user to an external site, and the
  // backslash spellings would reach the caller as a target its own guard rejects with an exception.
  // Every leading slash spelling collapses to one local slash.
  public static string StripUnsafeLeadingSlashes(string uri) =>
    uri.StartsWith("//", StringComparison.Ordinal)
      || uri.StartsWith("/\\", StringComparison.Ordinal)
      || uri.StartsWith("\\", StringComparison.Ordinal)
      ? "/" + uri.TrimStart('/', '\\')
      : uri;
}
