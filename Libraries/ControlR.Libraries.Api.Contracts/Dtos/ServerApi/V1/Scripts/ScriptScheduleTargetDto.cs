namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

/// <summary>
/// One thing a schedule fans out to. Only the id matching <see cref="Kind"/> is set.
/// </summary>
public record ScriptScheduleTargetDto(
  ScriptScheduleTargetKind Kind,
  Guid? DeviceId,
  Guid? DeviceGroupId,
  Guid? TagId,
  Guid? CustomerId = null);
