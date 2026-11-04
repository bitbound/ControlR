using System.Diagnostics.CodeAnalysis;

namespace ControlR.Mcp;

/// <summary>
/// The hub endpoint, credential, and tenant. All come from the environment only, so nothing about a
/// particular deployment is baked into the assembly.
/// </summary>
public sealed class ControlRHubConfig
{
  public const string BaseUrlVariableName = "CONTROLR_BASE_URL";
  public const string PatVariableName = "CONTROLR_PAT";
  public const string TenantIdVariableName = "CONTROLR_TENANT_ID";

  public required Uri BaseUrl { get; init; }

  public required string PersonalAccessToken { get; init; }

  public required Guid TenantId { get; init; }

  /// <summary>
  /// Reads and validates the environment. <paramref name="error"/> names the offending variable and
  /// never carries its value, so the credential cannot reach the terminal through a failure path.
  /// </summary>
  public static bool TryCreate(
    [NotNullWhen(true)] out ControlRHubConfig? config,
    [NotNullWhen(false)] out string? error)
  {
    config = null;
    error = null;

    var baseUrl = Read(Environment.GetEnvironmentVariable(BaseUrlVariableName));
    var pat = Read(Environment.GetEnvironmentVariable(PatVariableName));
    var tenantId = Read(Environment.GetEnvironmentVariable(TenantIdVariableName));

    var missing = new List<string>();
    if (baseUrl is null)
    {
      missing.Add(BaseUrlVariableName);
    }

    if (pat is null)
    {
      missing.Add(PatVariableName);
    }

    if (tenantId is null)
    {
      missing.Add(TenantIdVariableName);
    }

    if (missing.Count > 1)
    {
      error = $"{string.Join(", ", missing[..^1])}, and {missing[^1]} are required environment variables.";
      return false;
    }

    if (baseUrl is null)
    {
      error = $"{BaseUrlVariableName} is a required environment variable. Set it to the base URL of " +
        "your ControlR hub, for example https://controlr.example.com.";
      return false;
    }

    if (pat is null)
    {
      error = $"{PatVariableName} is a required environment variable. Set it to a personal access " +
        "token issued by your ControlR hub.";
      return false;
    }

    if (tenantId is null)
    {
      error = $"{TenantIdVariableName} is a required environment variable. Set it to the id of the " +
        "tenant that owns the devices this server talks to.";
      return false;
    }

    // A scheme-less or relative value would fail later on every request, so it is rejected here.
    if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var parsed) ||
        (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
    {
      error = $"{BaseUrlVariableName} must be an absolute http or https URL. The configured value is " +
        "not one.";
      return false;
    }

    // Leading-slash request URIs drop a path base when HttpClient resolves them against the base
    // address, so a prefixed URL would connect the hub yet break every REST route.
    if (parsed.AbsolutePath != "/")
    {
      error = $"{BaseUrlVariableName} must be the root URL of your ControlR hub, for example " +
        "https://controlr.example.com. A URL with a path base, such as " +
        "https://controlr.example.com/controlr, is not supported.";
      return false;
    }

    // The hub answers 400 for an empty tenant before a request reaches a controller, so a value that
    // could never work is refused here instead of on every tool call.
    if (!Guid.TryParse(tenantId, out var parsedTenantId) || parsedTenantId == Guid.Empty)
    {
      error = $"{TenantIdVariableName} must be a non-empty GUID. The configured value is not one.";
      return false;
    }

    config = new ControlRHubConfig
    {
      BaseUrl = parsed,
      PersonalAccessToken = pat,
      TenantId = parsedTenantId,
    };
    return true;
  }

  private static string? Read(string? value)
  {
    return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
  }
}
