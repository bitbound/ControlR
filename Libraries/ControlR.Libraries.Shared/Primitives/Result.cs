using System.Diagnostics.CodeAnalysis;
using System.Runtime.Serialization;
using System.Text.Json.Serialization;

namespace ControlR.Libraries.Shared.Primitives;

/// <summary>
/// Describes the success or failure of any kind of operation.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public class Result
{
  [JsonConstructor]
  [SerializationConstructor]
  public Result(bool isSuccess, string reason = "")
  {
    if (!isSuccess && string.IsNullOrWhiteSpace(reason))
    {
      throw new ArgumentException("A reason or exception must be supplied for an unsuccessful result.");
    }

    IsSuccess = isSuccess;
    Reason = reason;
  }

  public Result(bool isSuccess, Exception? exception, string reason)
  {
    IsSuccess = isSuccess;
    Exception = exception;
    Reason = reason;
  }

  private Result(Exception ex)
  {
    IsSuccess = false;
    Reason = ex.Message;
    Exception = ex;
  }

  private Result(Exception ex, string reason)
  {
    IsSuccess = false;
    Reason = reason;
    Exception = ex;
  }

  [IgnoreDataMember]
  [IgnoreMember]
  public Exception? Exception { get; init; }

  [IgnoreDataMember]
  [IgnoreMember]
  [MemberNotNullWhen(true, nameof(Exception))]
  public bool HadException => Exception is not null;

  [Key(nameof(IsSuccess))]
  [MemberNotNullWhen(false, nameof(Reason))]
  public bool IsSuccess { get; init; }

  [Key(nameof(Reason))]
  public string Reason { get; init; } = string.Empty;

  public static Result Fail(string reason)
  {
    return new Result(false, reason);
  }

  public static Result Fail(Exception ex)
  {
    return new Result(ex);
  }

  public static Result Fail(Exception ex, string reason)
  {
    return new Result(ex, reason);
  }

  public static Result<T> Fail<T>(string reason)
  {
    return new Result<T>(reason);
  }

  public static Result<T> Fail<T>(Exception ex)
  {
    return new Result<T>(ex);
  }

  public static Result<T> Fail<T>(Exception ex, string reason)
  {
    return new Result<T>(ex, reason);
  }

  public static Result Ok()
  {
    return new Result(true);
  }

  public static Result<T> Ok<T>(T value)
  {
    return new Result<T>(value);
  }

  public Result Log<TLogger>(ILogger<TLogger> logger)
  {
    logger.LogResult(this);
    return this;
  }

  /// <summary>
  /// Carries this result's outcome into a typed result, so a caller can return a failure unchanged or
  /// attach the value that describes a success.
  /// </summary>
  public Result<TNewValue> ToResult<TNewValue>(TNewValue value)
  {
    if (IsSuccess)
    {
      return Result.Ok(value);
    }

    return Result.Fail<TNewValue>(Exception ?? new InvalidOperationException(Reason), Reason);
  }
}
