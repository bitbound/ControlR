using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// One validated script result waiting to be written. The tenant is the one authenticated on the
/// uploading device's signature, captured at intake so the drain can check it against the row without
/// re-reading the device.
/// </summary>
public record ScriptResultBatchItem(ScriptResultRequestDto Dto, Guid TenantId);