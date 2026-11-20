
namespace ControlR.ApiClient;

internal sealed record ApiCredentials(
  string? PersonalAccessToken,
  string? ServiceAccountApiKey,
  BearerCredential? Bearer);
