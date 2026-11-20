using System.Diagnostics.CodeAnalysis;
using System.Runtime.Serialization;
using System.Text.Json.Serialization;

namespace ControlR.Libraries.Shared.Primitives;

/// <summary>
/// Describes the success or failure of any kind of operation.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public class Result<T>
{
  [JsonConstructor]
  [SerializationConstructor]
  public Result(T? value, bool isSuccess, string reason)
  {
    Value = value;
    IsSuccess = isSuccess;
    Reason = reason;
  }

  /// <summary>
  /// Returns a successful result with the given value.
  /// </summary>
  /// <param name="value"></param>
  public Result(T value)
  {
    IsSuccess = true;
    Value = value;
  }

  /// <summary>
  /// Returns an unsuccessful result with the given exception.
  /// </summary>
  /// <param name="exception"></param>
  public Result(Exception exception)
  {
    IsSuccess = false;
    Exception = exception;
    Reason = exception.Message;
  }

  /// <summary>
  /// Returns an unsuccessful result with the given exception and reason.
  /// </summary>
  /// <param name="exception"></param>
  /// <param name="reason"></param>
  public Result(Exception exception, string reason)
  {
    IsSuccess = false;
    Exception = exception;
    Reason = reason;
  }

  /// <summary>
  ///  Returns an unsuccessful result with the given reason.
  /// </summary>
  /// <param name="reason"></param>
  public Result(string reason)
  {
    IsSuccess = false;
    Reason = reason;
  }

  [IgnoreDataMember]
  [IgnoreMember]
  public Exception? Exception { get; init; }

  [IgnoreDataMember]
  [IgnoreMember]
  [MemberNotNullWhen(true, nameof(Exception))]
  public bool HadException => Exception is not null;

  [Key(nameof(IsSuccess))]
  [MemberNotNullWhen(true, nameof(Value))]
  [MemberNotNullWhen(false, nameof(Reason))]
  public bool IsSuccess { get; init; }

  [Key(nameof(Reason))]
  public string Reason { get; init; } = string.Empty;

  [Key(nameof(Value))]
  public T? Value { get; init; }

  public Result<T> Log<TLogger>(ILogger<TLogger> logger)
  {
    logger.LogResult(this);
    return this;
  }

  public Result ToResult()
  {
    return new Result(IsSuccess, Exception, Reason);
  }

  public Result<TNewValue> ToResult<TNewValue>(TNewValue value)
  {
    if (IsSuccess)
    {
      return Result.Ok(value);
    }
    return Result.Fail<TNewValue>(Exception ?? new InvalidOperationException(Reason), Reason);
  }
}
