using System.Security.Cryptography;
using System.Text;
using ControlR.Libraries.Shared.Helpers;
using ControlR.Web.ServiceDefaults;

var builder = DistributedApplication.CreateBuilder(args);

// Dev-only credentials. The controlr-ui skill carries the same pair.
const string BootstrapAdminEmail = "admin@controlr.local";
const string BootstrapAdminPassword = "LocalAdminPass1!";

// Derived from the checkout, so two stacks can run at once and no device row piles up per run.
var instanceId = $"aspire-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppContext.BaseDirectory)))[..8].ToLowerInvariant()}";

var pgUser = builder.AddParameter("PgUser", true);
var pgPassword = builder.AddParameter("PgPassword", true);

// A volume name opts into the shared database, where the 5432 bind stops a second writer on it.
var sharedVolumeName = builder.Configuration["Parameters:PgDataVolume"];
var useSharedDatabase = !string.IsNullOrWhiteSpace(sharedVolumeName);

var postgres = builder
  .AddPostgres(ServiceNames.Postgres, pgUser, pgPassword, port: useSharedDatabase ? 5432 : null)
  .ExcludeFromManifest();

if (useSharedDatabase)
{
  postgres = postgres
    .WithLifetime(ContainerLifetime.Persistent)
    .WithDataVolume(sharedVolumeName);
}

var pgEndpoint = postgres.GetEndpoint("tcp");

// Dev-only. Production keeps RedisOptions:Enabled false until the multi-node state work lands.
var redis = builder
  .AddRedis(ServiceNames.Redis)
  .ExcludeFromManifest();

// Legacy project resources, kept for hot reload until Aspire 17 v2 supports it natively.
#pragma warning disable CS0618 // Type or member is obsolete
var web = builder
  .AddProject(
    ServiceNames.Controlr,
    "../ControlR.Web.Server/ControlR.Web.Server.csproj",
    launchProfileName: "https")
  .WithEnvironment("POSTGRES_USER", pgUser)
  .WithEnvironment("POSTGRES_PASSWORD", pgPassword)
  .WithEnvironment("ControlR_POSTGRES_HOST", pgEndpoint.Property(EndpointProperty.Host))
  .WithEnvironment("ControlR_POSTGRES_PORT", pgEndpoint.Property(EndpointProperty.Port))
  .WithEnvironment("ControlR_RedisOptions__Enabled", "true")
  .WithEnvironment("ControlR_RedisOptions__ConnectionString", redis.Resource.ConnectionStringExpression)
  .WithEnvironment("ControlR_Bootstrap__AdminEmail", BootstrapAdminEmail)
  .WithEnvironment("ControlR_Bootstrap__AdminPassword", BootstrapAdminPassword)
  .WithReference(postgres)
  .WaitFor(postgres)
  .WaitFor(redis);

var webEndpoint = web.GetEndpoint("http");
var webSecureEndpoint = web.GetEndpoint("https");

// The server's development settings pin these origins, which go wrong once Aspire picks ports.
web
  .WithEnvironment("ControlR_AppOptions__PublicBaseUrl", webEndpoint)
  .WithEnvironment("ControlR_AppOptions__CorsAllowedOrigins__0", webEndpoint)
  .WithEnvironment("ControlR_AppOptions__CorsAllowedOrigins__1", webSecureEndpoint);

var agentCountParameter = builder.AddParameter("AgentCount", false);
var agentCountValue = await agentCountParameter.Resource.GetValueAsync(CancellationToken.None);
if (!int.TryParse(agentCountValue, out var agentCount) || agentCount < 1)
{
  throw new InvalidOperationException(
    $"Parameters:AgentCount must be a whole number of at least 1, and was '{agentCountValue}'.");
}

// Above the load tester's 0-based range, so simulated and real device ids stay distinct.
const int DeviceIdSeedBase = 1000;

// The agent's development settings pin one device id for every Debug agent, so each gets an override.
for (var i = 1; i <= agentCount; i++)
{
  var suffix = i == 1 ? string.Empty : $"-{i}";
  var agentInstanceId = $"{instanceId}{suffix}";

  var agent = builder
    .AddProject(
      $"{ServiceNames.ControlrAgent}{suffix}",
      "../ControlR.Agent/ControlR.Agent.csproj",
      launchProfileName: "Run")
    .WithEnvironment("AppOptions__ServerUri", webEndpoint)
    .WithEnvironment("AppOptions__DeviceId", DeterministicGuid.Create(DeviceIdSeedBase + i).ToString())
    .WithArgs("run", "-i", agentInstanceId)
    .WaitFor(web)
    .ExcludeFromManifest();

  // The agent's watcher skips launching the desktop client in debug mode, so the AppHost starts it.
  builder
    .AddProject(
      $"{ServiceNames.DesktopClient}{suffix}",
      "../ControlR.DesktopClient/ControlR.DesktopClient.csproj",
      launchProfileName: "Run")
    .WithArgs("--instance-id", agentInstanceId)
    .WaitFor(agent)
    .ExcludeFromManifest();
}

builder
  .AddProject(
    ServiceNames.Assist,
    "../ControlR.Assist/ControlR.Assist.csproj")
  .WithEnvironment("AppOptions__ServerUri", webEndpoint)
  .WaitFor(web)
  .ExcludeFromManifest();

builder.Build().Run();
#pragma warning restore CS0618 // Type or member is obsolete
