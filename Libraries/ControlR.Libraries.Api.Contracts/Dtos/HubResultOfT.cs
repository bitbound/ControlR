using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace ControlR.Libraries.Api.Contracts.Dtos;

/// <summary>
/// Describes the success or failure of any kind of operation.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public class HubResult<T> : HubResult
{
  [JsonConstructor]
  [SerializationConstructor]
  public HubResult(
    T? value,
    bool isSuccess,
    string? reason = null,
    OperationFailureCode failureCode = OperationFailureCode.Unknown)
    : base(isSuccess, reason, failureCode)
  {
    if (!isSuccess && string.IsNullOrWhiteSpace(reason))
    {
      throw new ArgumentException("A reason must be supplied for an unsuccessful result.");
    }

    Value = value;
    IsSuccess = isSuccess;
    Reason = reason;
    FailureCode = failureCode;
  }


  [MemberNotNullWhen(true, nameof(Value))]
  public override bool IsSuccess { get; init; }

  public T? Value { get; init; }
}
