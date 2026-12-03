using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.Json.Serialization;

namespace ControlR.Libraries.Api.Contracts.Dtos;

/// <summary>
/// Describes the success or failure of any kind of operation.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public class ApiResult<T>
{
  [JsonConstructor]
  [SerializationConstructor]
  public ApiResult(
    T? value,
    bool isSuccess,
    HttpStatusCode? statusCode,
    string? reason = null,
    HttpRequestError? httpRequestError = null)
  {
    if (!isSuccess && string.IsNullOrWhiteSpace(reason))
    {
      throw new ArgumentException("A reason must be supplied for an unsuccessful result.");
    }

    Value = value;
    IsSuccess = isSuccess;
    Reason = reason;
    StatusCode = statusCode;
    HttpRequestError = httpRequestError;
  }

  public HttpRequestError? HttpRequestError { get; }
  [MemberNotNullWhen(true, nameof(Value))]
  [MemberNotNullWhen(false, nameof(Reason))]
  public bool IsSuccess { get; init; }
  public string? Reason { get; init; }
  public HttpStatusCode? StatusCode { get; }
  public T? Value { get; init; }

  public override string ToString()
  {
    var builder = new StringBuilder();
    builder.Append($"IsSuccess: {IsSuccess}");

    if (StatusCode is not null)
    {
      builder.Append($", StatusCode: {(int)StatusCode.Value} ({StatusCode.Value})");
    }

    if (HttpRequestError is not null)
    {
      builder.Append($", HttpRequestError: {HttpRequestError}");
    }

    if (!string.IsNullOrWhiteSpace(Reason))
    {
      builder.Append($", Reason: {Reason}");
    }

    return builder.ToString();
  }
}
