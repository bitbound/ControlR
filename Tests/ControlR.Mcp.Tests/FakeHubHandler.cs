using System.Net;
using System.Net.Http.Headers;

namespace ControlR.Mcp.Tests;

/// <summary>
/// Serves canned responses so a test can assert on the request the client produced without any
/// network. Responses are handed out in the order they are queued.
/// </summary>
internal sealed class FakeHubHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] responders)
  : HttpMessageHandler
{
  private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responders = new(responders);

  public List<CapturedRequest> Requests { get; } = [];

  public IReadOnlyList<CapturedRequest> Captured => Requests;

  protected override async Task<HttpResponseMessage> SendAsync(
    HttpRequestMessage request,
    CancellationToken cancellationToken)
  {
    var body = request.Content is null
      ? null
      : await request.Content.ReadAsStringAsync(cancellationToken);

    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var pair in request.Headers)
    {
      headers[pair.Key] = string.Join(',', pair.Value);
    }

    if (request.Content?.Headers.ContentType is { } contentType)
    {
      headers["Content-Type"] = contentType.ToString();
    }

    Requests.Add(new CapturedRequest(request.Method.Method, request.RequestUri!, headers, body));

    if (_responders.Count == 0)
    {
      throw new InvalidOperationException($"No canned response is queued for {request.Method} {request.RequestUri}.");
    }

    return _responders.Dequeue()(request);
  }

  public static HttpResponseMessage Json(string payload, HttpStatusCode statusCode = HttpStatusCode.OK)
  {
    return new HttpResponseMessage(statusCode)
    {
      Content = new StringContent(payload, Encoding.UTF8, "application/json"),
    };
  }

  public static HttpResponseMessage Bytes(byte[] payload, string contentType)
  {
    var response = new HttpResponseMessage(HttpStatusCode.OK)
    {
      Content = new ByteArrayContent(payload),
    };

    response.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
    return response;
  }

  public static HttpResponseMessage NoContent()
  {
    return new HttpResponseMessage(HttpStatusCode.NoContent);
  }

  public sealed record CapturedRequest(
    string Method,
    Uri Uri,
    IReadOnlyDictionary<string, string> Headers,
    string? Body);
}
