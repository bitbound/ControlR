using ControlR.ApiClient.Interfaces.Agent;

namespace ControlR.ApiClient;

internal partial class AgentApi(ControlrApi client) :
  IControlrAgentApi,
  IAgentDeploymentApi,
  IAgentDevicesApi,
  IAgentScriptDispatchApi,
  IAgentScriptApi,
  IAgentUpdateApi
{
  private readonly ControlrApi _client = client;

  public IAgentDeploymentApi Deployment => this;
  public IAgentDevicesApi Devices => this;
  public IAgentScriptDispatchApi ScriptDispatches => this;
  public IAgentScriptApi ScriptResults => this;
  public IAgentUpdateApi Updates => this;
}
