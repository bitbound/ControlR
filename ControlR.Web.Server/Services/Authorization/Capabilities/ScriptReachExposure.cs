namespace ControlR.Web.Server.Services.Authorization.Capabilities;

/// <summary>
/// The group, customer, or tag a change adds to its devices, named the way a schedule target names it.
/// </summary>
public readonly record struct ScriptReachExposure(ScriptScheduleTargetKind Kind, Guid Id);
