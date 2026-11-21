using System.Diagnostics.CodeAnalysis;

namespace ControlR.Web.Server.Primitives;

/// <summary>
/// Describes the success or failure of an HTTP operation with error codes and a value.
/// </summary>
public class HttpResult<T>
{
  /// <summary>
  /// Returns a successful result with the given value.
  /// </summary>
  /// <param name="value"></param>
  public HttpResult(T value)
  {
    IsSuccess = true;
    Value = value;
    ErrorCode = HttpResultErrorCode.None;
  }
  /// <summary>
  /// Returns an unsuccessful result with the given error code and exception.
  /// </summary>
  /// <param name="exception"></param>
  /// <param name="errorCode"></param>
  public HttpResult(Exception exception, HttpResultErrorCode errorCode)
  {
    IsSuccess = false;
    Exception = exception;
    ErrorCode = errorCode;
    Reason = exception.Message;
  }
  /// <summary>
  /// Returns an unsuccessful result with the given error code, exception and reason.
  /// </summary>
  /// <param name="exception"></param>
  /// <param name="errorCode"></param>
  /// <param name="reason"></param>
  public HttpResult(Exception exception, HttpResultErrorCode errorCode, string reason)
  {
    IsSuccess = false;
    Exception = exception;
    ErrorCode = errorCode;
    Reason = reason;
  }
  public HttpResult(
    Exception exception,
    HttpResultErrorCode errorCode,
    string reason,
    Dictionary<string, object?>? extensions)
  {
    IsSuccess = false;
    Exception = exception;
    ErrorCode = errorCode;
    Reason = reason;
    Extensions = extensions;
  }
  /// <summary>
  ///  Returns an unsuccessful result with the given error code and reason.
  /// </summary>
  /// <param name="errorCode"></param>
  /// <param name="reason"></param>
  public HttpResult(HttpResultErrorCode errorCode, string reason)
  {
    IsSuccess = false;
    ErrorCode = errorCode;
    Reason = reason;
  }
  public HttpResult(
    HttpResultErrorCode errorCode,
    string reason,
    Dictionary<string, object?>? extensions)
  {
    IsSuccess = false;
    ErrorCode = errorCode;
    Reason = reason;
    Extensions = extensions;
  }

  public HttpResultErrorCode ErrorCode { get; init; }
  public Exception? Exception { get; init; }
  public Dictionary<string, object?>? Extensions { get; init; }
  [MemberNotNullWhen(true, nameof(Exception))]
  public bool HadException => Exception is not null;
  [MemberNotNullWhen(true, nameof(Value))]
  [MemberNotNullWhen(false, nameof(Reason))]
  public bool IsSuccess { get; init; }
  public string Reason { get; init; } = string.Empty;
  public T? Value { get; init; }

  public HttpResult ToHttpResult()
  {
    return new HttpResult(IsSuccess, Exception, ErrorCode, Reason)
    {
      Extensions = Extensions
    };
  }

  public HttpResult<TNewValue> ToHttpResult<TNewValue>(TNewValue value)
  {
    if (IsSuccess)
    {
      return HttpResult.Ok(value);
    }
    return HttpResult.Fail<TNewValue>(
      Exception ?? new InvalidOperationException(Reason),
      ErrorCode,
      Reason);
  }
}
