namespace ControlR.Mcp.Tests;

/// <summary>
/// Sets the environment variables the server reads and restores them afterwards, so configuration
/// tests do not leak state into each other or into a developer's shell.
/// </summary>
internal sealed class EnvironmentScope : IDisposable
{
  private readonly string? _previousBaseUrl;
  private readonly string? _previousPat;
  private readonly string? _previousTenantId;

  public EnvironmentScope(
    string? baseUrl = null,
    string? pat = null,
    string? tenantId = HubTestHost.TenantId)
  {
    _previousBaseUrl = Environment.GetEnvironmentVariable(ControlRHubConfig.BaseUrlVariableName);
    _previousPat = Environment.GetEnvironmentVariable(ControlRHubConfig.PatVariableName);
    _previousTenantId = Environment.GetEnvironmentVariable(ControlRHubConfig.TenantIdVariableName);

    Environment.SetEnvironmentVariable(ControlRHubConfig.BaseUrlVariableName, baseUrl);
    Environment.SetEnvironmentVariable(ControlRHubConfig.PatVariableName, pat);
    Environment.SetEnvironmentVariable(ControlRHubConfig.TenantIdVariableName, tenantId);
  }

  public void Dispose()
  {
    Environment.SetEnvironmentVariable(ControlRHubConfig.BaseUrlVariableName, _previousBaseUrl);
    Environment.SetEnvironmentVariable(ControlRHubConfig.PatVariableName, _previousPat);
    Environment.SetEnvironmentVariable(ControlRHubConfig.TenantIdVariableName, _previousTenantId);
  }
}
