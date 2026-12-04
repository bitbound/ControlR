using System.Security.Cryptography;
using System.Text;
using ControlR.Libraries.Shared.Helpers;
using ControlR.Web.ServiceDefaults;

var builder = DistributedApplication.CreateBuilder(args);

// Dev-only credentials for the admin this stack creates on a fresh database. The controlr-ui skill
// carries the same pair so an agent can sign in without being told them.
const string BootstrapAdminEmail = "admin@controlr.local";
const string BootstrapAdminPassword = "LocalAdminPass1!";

// The agent's settings file, logs, and IPC pipe are all keyed by its instance id, and both launch
// profiles hardcode that to "localhost". Deriving a stable id from this AppHost's own output directory
// gives every checkout its own agent identity, so two checkouts can run at once, while one checkout keeps
// the same identity across runs.
var instanceId = $"aspire-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppContext.BaseDirectory)))[..8].ToLowerInvariant()}";

var pgUser = builder.AddParameter("PgUser", true);
var pgPassword = builder.AddParameter("PgPassword", true);

// A volume name opts into the shared dev database, which is the docker-compose volume this server
// mounts directly. Binding 5432 turns a running compose Postgres into a startup failure for this
// container rather than a second writer on the same data directory. With no volume the stack gets
// its own throwaway database on a port of Aspire's choosing, so a run cannot damage the shared one.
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

// Dev-only. Production keeps RedisOptions:Enabled false until the multi-node state work lands, so
// this is the only place the Redis-enabled server path runs against a real Redis.
var redis = builder
  .AddRedis(ServiceNames.Redis)
  .ExcludeFromManifest();

// The .NET projects stay on the legacy project resource (AddProject, not AddDotnetProject) for
// hot reload. Once Aspire 17 v2 supports hot reload natively, these legacy project resources,
// the new project APIs can be used.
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

// The server's development settings pin the origin it hands out and the origins it allows, so both
// are wrong as soon as Aspire assigns a port of its own.
web
  .WithEnvironment("ControlR_AppOptions__PublicBaseUrl", webEndpoint)
  .WithEnvironment("ControlR_AppOptions__CorsAllowedOrigins__0", webEndpoint)
  .WithEnvironment("ControlR_AppOptions__CorsAllowedOrigins__1", webSecureEndpoint);

// The dashboard's address and browser token exist only once it is running, and Aspire 17 keeps the
// API that reads them internal to the AppHost, so the server's log link stays on its development
// default. Read the live dashboard URL from the aspire start output or aspire describe.

// Each agent is one device in the dashboard. Parameters:AgentCount sets how many, and its default lives
// in appsettings.Development.json.
var agentCountParameter = builder.AddParameter("AgentCount", false);
var agentCountValue = await agentCountParameter.Resource.GetValueAsync(CancellationToken.None);
if (!int.TryParse(agentCountValue, out var agentCount) || agentCount < 1)
{
  throw new InvalidOperationException(
    $"Parameters:AgentCount must be a whole number of at least 1, and was '{agentCountValue}'.");
}

// The load tester derives its simulated device ids from 0-based agent indices, so the real agents take a
// range above that and stay distinct from them.
const int DeviceIdSeedBase = 1000;

// Each agent needs its own instance id and its own device id. The instance id keys the settings file,
// logs, and IPC pipe, and the device id is the row the server tracks. The agent's development settings
// pin one device id for every Debug agent, so the AppHost has to override it per agent.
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

  // The agent's desktop client watcher skips launching in debug mode, so the AppHost starts it
  // the way the Full Stack IDE profile does. It retries the agent's pipe for 60s before exiting.
  builder
    .AddProject(
      $"{ServiceNames.DesktopClient}{suffix}",
      "../ControlR.DesktopClient/ControlR.DesktopClient.csproj",
      launchProfileName: "Run")
    .WithArgs("--instance-id", agentInstanceId)
    .WaitFor(agent)
    .ExcludeFromManifest();
}

// Assist reads the same setting the agent does, which stands in for the server URL a person would
// otherwise type and confirm.
builder
  .AddProject(
    ServiceNames.Assist,
    "../ControlR.Assist/ControlR.Assist.csproj")
  .WithEnvironment("AppOptions__ServerUri", webEndpoint)
  .WaitFor(web)
  .ExcludeFromManifest();

builder.Build().Run();
#pragma warning restore CS0618 // Type or member is obsolete
