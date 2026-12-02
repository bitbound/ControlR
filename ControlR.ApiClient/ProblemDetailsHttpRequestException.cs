using System.Net;

namespace ControlR.ApiClient;

/// <summary>
/// An HTTP failure whose server answered with a ProblemDetails body, carrying that body's extension
/// tokens so <see cref="ControlrApi" /> can copy them onto the failed result.
/// </summary>
internal sealed class ProblemDetailsHttpRequestException(
  string message,
  HttpStatusCode? statusCode,
  IReadOnlyDictionary<string, string?> extensions) : HttpRequestException(message, null, statusCode)
{
  public IReadOnlyDictionary<string, string?> Extensions { get; } = extensions;
}
