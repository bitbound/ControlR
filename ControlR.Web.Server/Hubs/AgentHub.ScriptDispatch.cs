using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;

namespace ControlR.Web.Server.Hubs;

public partial class AgentHub
{
  /// <summary>
  ///   Moves a device's run record from Dispatched to Running when the agent confirms receipt. The
  ///   connection's authenticated identity is the authority for which device may ack, so a forged
  ///   acknowledgment for another device is refused. Carries no result; the result uploads over the API.
  /// </summary>
  public async Task<HubResult> AcknowledgeScriptDispatch(ScriptDispatchAckDto dto)
  {
    if (Identity is not { } identity)
    {
      return HubResult.Fail("The connection is not authenticated.");
    }

    if (identity.DeviceId != dto.DeviceId)
    {
      _logger.LogWarning(
        "Rejected script dispatch ack naming device {DeviceId}. Connection {ConnectionId} authenticated as {AuthenticatedDeviceId}.",
        dto.DeviceId, Context.ConnectionId, identity.DeviceId);
      return HubResult.Fail("The acknowledgment names a different device.");
    }

    var rows = await _appDb.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x =>
        x.RunId == dto.RunId &&
        x.DeviceId == dto.DeviceId &&
        x.ExecutionId == dto.ExecutionId &&
        x.TenantId == identity.TenantId &&
        x.Status == ScriptRunResultStatus.Dispatched)
      .ExecuteUpdateAsync(
        setters => setters.SetProperty(x => x.Status, ScriptRunResultStatus.Running),
        Context.ConnectionAborted);

    return rows == 1 ?
      HubResult.Ok() :
      HubResult.Fail("No dispatched run matches this acknowledgment.");
  }
}