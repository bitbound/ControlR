using ControlR.ApiClient;
using ControlR.ApiClient.Interfaces.V1;

namespace ControlR.Mcp.Tests;

/// <summary>
/// Builds the real ControlR API client over a fake transport, so a test exercises the same code path
/// the server uses and still never touches a network.
/// </summary>
internal static class HubTestHost
{
  public const string BaseUrl = "https://hub.example.com/";
  public const string Pat = "test-token-never-logged";
  public const string TenantId = "e0b9b1d0-731f-4835-a571-bca20a3b6ea7";

  public static ControlRHubConfig Config()
  {
    return new ControlRHubConfig
    {
      BaseUrl = new Uri(BaseUrl),
      PersonalAccessToken = Pat,
      TenantId = Guid.Parse(TenantId),
    };
  }

  public static ServiceProvider Create(FakeHubHandler handler)
  {
    var services = new ServiceCollection();
    services.AddLogging();

    services.AddControlrApiClient(
      options =>
      {
        options.BaseUrl = new Uri(BaseUrl);
        options.PersonalAccessToken = Pat;
      },
      builder => builder.ConfigurePrimaryHttpMessageHandler(() => handler));

    return services.BuildServiceProvider();
  }

  public static IControlrV1Api V1(ServiceProvider provider)
  {
    return provider.GetRequiredService<IControlrV1Api>();
  }
}
