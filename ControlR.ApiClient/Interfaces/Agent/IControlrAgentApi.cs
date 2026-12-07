namespace ControlR.ApiClient.Interfaces.Agent;

public interface IControlrAgentApi
{
  IAgentDeploymentApi Deployment { get; }
  IAgentDevicesApi Devices { get; }
  IAgentScriptDispatchApi ScriptDispatches { get; }
  IAgentScriptApi ScriptResults { get; }
  IAgentUpdateApi Updates { get; }
}
