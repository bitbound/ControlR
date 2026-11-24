using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

namespace ControlR.Web.Server.Services.Scripts;

public record ScriptResultBatchItem(ScriptResultRequestDto Dto, Guid TenantId);
