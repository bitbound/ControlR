namespace ControlR.Web.Server.Authn;

internal static class RedirectSanitizer
{
  // A protocol-relative target ("//host/path") passes the relative-URI check and sends the user to
  // an external site, so its host is stripped and only the path survives.
  public static string StripProtocolRelativePrefix(string uri) =>
    uri.StartsWith("//", StringComparison.Ordinal) || uri.StartsWith("/\\", StringComparison.Ordinal)
      ? "/" + uri.TrimStart('/', '\\')
      : uri;
}
