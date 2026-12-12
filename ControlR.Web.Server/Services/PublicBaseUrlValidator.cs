
namespace ControlR.Web.Server.Services;

/// <summary>
/// Validates the configured <see cref="AppOptions.PublicBaseUrl"/> value.
/// </summary>
/// <remarks>
/// Startup shares this rule so a misconfigured value is reported once at boot, with the same definition
/// of a usable origin that <see cref="PublicUrlProvider"/> applies to every link.
/// </remarks>
internal static class PublicBaseUrlValidator
{
  /// <summary>
  /// Normalizes a configured base URL to an origin with no trailing slash.
  /// </summary>
  /// <param name="configuredBaseUrl">The configured value.</param>
  /// <param name="rejectionReason">
  /// Why the value cannot serve as an origin when it cannot. <see langword="null"/> when it can.
  /// </param>
  /// <returns>The normalized origin, or <see langword="null"/> when the value is unusable.</returns>
  internal static string? TryNormalize(string? configuredBaseUrl, out string? rejectionReason)
  {
    rejectionReason = null;

    if (string.IsNullOrWhiteSpace(configuredBaseUrl))
    {
      rejectionReason = "it is not set";
      return null;
    }

    var trimmed = configuredBaseUrl.Trim().TrimEnd('/');

    // This app is served from the site root, so a configured path would produce broken links.
    if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
        (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
        string.IsNullOrEmpty(uri.Host) ||
        uri.AbsolutePath != "/" ||
        !string.IsNullOrEmpty(uri.Query) ||
        !string.IsNullOrEmpty(uri.Fragment) ||
        !string.IsNullOrEmpty(uri.UserInfo))
    {
      rejectionReason = "it is not an absolute http(s) origin free of a path, query, fragment, or user info";
      return null;
    }

    return trimmed;
  }
}
