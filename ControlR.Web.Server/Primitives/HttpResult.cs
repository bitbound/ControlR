using System.Diagnostics.CodeAnalysis;

namespace ControlR.Web.Server.Primitives;

/// <summary>
/// Describes the success or failure of an HTTP operation with error codes.
/// This is designed to be used by services invoked by HTTP endpoints, so the result can
/// be converted to an appropriate HTTP response based on the error code and reason.
/// </summary>
public class HttpResult
{
  public HttpResult(bool isSuccess, HttpResultErrorCode errorCode = HttpResultErrorCode.None, string reason = "")
  {
    if (!isSuccess && errorCode == HttpResultErrorCode.None)
    {
      throw new ArgumentException("An error code must be supplied for an unsuccessful result.");
    }

    if (isSuccess && errorCode != HttpResultErrorCode.None)
    {
      throw new ArgumentException("Error code must be None for successful results.");
    }

    IsSuccess = isSuccess;
    ErrorCode = errorCode;
    Reason = reason;
  }
  public HttpResult(bool isSuccess, Exception? exception, HttpResultErrorCode errorCode, string reason)
  {
    if (!isSuccess && errorCode == HttpResultErrorCode.None)
    {
      throw new ArgumentException("An error code must be supplied for an unsuccessful result.");
    }

    IsSuccess = isSuccess;
    Exception = exception;
    ErrorCode = errorCode;
    Reason = reason;
  }

  private HttpResult(Exception ex, HttpResultErrorCode errorCode)
  {
    IsSuccess = false;
    Reason = ex.Message;
    Exception = ex;
    ErrorCode = errorCode;
  }
  private HttpResult(Exception ex, HttpResultErrorCode errorCode, string reason)
  {
    IsSuccess = false;
    Reason = reason;
    Exception = ex;
    ErrorCode = errorCode;
  }
  private HttpResult(
    Exception ex,
    HttpResultErrorCode errorCode,
    string reason,
    Dictionary<string, object?>? extensions)
  {
    IsSuccess = false;
    Reason = reason;
    Exception = ex;
    ErrorCode = errorCode;
    Extensions = extensions;
  }

  public HttpResultErrorCode ErrorCode { get; init; }
  public Exception? Exception { get; init; }
  public Dictionary<string, object?>? Extensions { get; init; }
  [MemberNotNullWhen(true, nameof(Exception))]
  public bool HadException => Exception is not null;
  [MemberNotNullWhen(false, nameof(Reason))]
  public bool IsSuccess { get; init; }
  public string Reason { get; init; } = string.Empty;

  public static HttpResult Fail(HttpResultErrorCode errorCode, string reason)
  {
    return new HttpResult(false, errorCode, reason);
  }

  public static HttpResult Fail(Exception ex, HttpResultErrorCode errorCode)
  {
    return new HttpResult(ex, errorCode);
  }

  public static HttpResult Fail(Exception ex, HttpResultErrorCode errorCode, string reason)
  {
    return new HttpResult(ex, errorCode, reason);
  }

  public static HttpResult Fail(
    HttpResultErrorCode errorCode,
    string reason,
    Dictionary<string, object?> extensions)
  {
    return new HttpResult(false, errorCode, reason) { Extensions = extensions };
  }

  public static HttpResult Fail(
    Exception ex,
    HttpResultErrorCode errorCode,
    string reason,
    Dictionary<string, object?> extensions)
  {
    return new HttpResult(ex, errorCode, reason, extensions);
  }

  public static HttpResult<T> Fail<T>(HttpResultErrorCode errorCode, string reason)
  {
    return new HttpResult<T>(errorCode, reason);
  }

  public static HttpResult<T> Fail<T>(Exception ex, HttpResultErrorCode errorCode)
  {
    return new HttpResult<T>(ex, errorCode);
  }

  public static HttpResult<T> Fail<T>(Exception ex, HttpResultErrorCode errorCode, string reason)
  {
    return new HttpResult<T>(ex, errorCode, reason);
  }

  public static HttpResult<T> Fail<T>(
    HttpResultErrorCode errorCode,
    string reason,
    Dictionary<string, object?> extensions)
  {
    return new HttpResult<T>(errorCode, reason, extensions);
  }

  public static HttpResult<T> Fail<T>(
    Exception ex,
    HttpResultErrorCode errorCode,
    string reason,
    Dictionary<string, object?> extensions)
  {
    return new HttpResult<T>(ex, errorCode, reason, extensions);
  }

  public static HttpResult Ok()
  {
    return new HttpResult(true);
  }

  public static HttpResult<T> Ok<T>(T value)
  {
    return new HttpResult<T>(value);
  }
}
