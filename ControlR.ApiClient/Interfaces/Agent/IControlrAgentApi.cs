namespace ControlR.ApiClient.Interfaces.Agent;

public interface IControlrAgentApi
{
  IAgentDeploymentApi Deployment { get; }
  IAgentDevicesApi Devices { get; }
  IAgentScriptApi ScriptResults { get; }
  IAgentUpdateApi Updates { get; }
}
