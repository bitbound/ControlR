namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

/// <summary>
/// A schedule that runs a given script. A caller deleting the script reads these to see what the delete stops.
/// </summary>
public record DependentScheduleDto(Guid Id, string Name);
