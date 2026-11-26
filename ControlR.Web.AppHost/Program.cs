using ControlR.Web.ServiceDefaults;

var builder = DistributedApplication.CreateBuilder(args);

var pgUser = builder.AddParameter("PgUser", true);
var pgPassword = builder.AddParameter("PgPassword", true);
var pgDataVolume = builder.AddParameter("PgDataVolume", false);
var volumeName = await pgDataVolume.Resource.GetValueAsync(CancellationToken.None) ?? "controlr-data";

// The dev database lives in the docker-compose volume, and this server mounts it directly.
// Binding 5432 turns a running compose Postgres into a startup failure for this container
// rather than a second writer on the same data directory.
var postgres = builder
    .AddPostgres(ServiceNames.Postgres, pgUser, pgPassword, port: 5432)
    .WithLifetime(ContainerLifetime.Persistent)
    .WithDataVolume(volumeName)
    .ExcludeFromManifest();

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
    .WithReference(postgres)
    .WaitFor(postgres)
    .WaitFor(redis);

var webEndpoint = web.GetEndpoint("http");

var agent = builder
  .AddProject(
    ServiceNames.ControlrAgent,
    "../ControlR.Agent/ControlR.Agent.csproj",
    launchProfileName: "Run")
  .WithEnvironment("AppOptions__ServerUri", webEndpoint)
  .WaitFor(web)
  .ExcludeFromManifest();

// The agent's desktop client watcher skips launching in debug mode, so the AppHost starts it
// the way the Full Stack IDE profile does. It retries the agent's pipe for 60s before exiting.
builder
  .AddProject(
    ServiceNames.DesktopClient,
    "../ControlR.DesktopClient/ControlR.DesktopClient.csproj",
    launchProfileName: "Run")
  .WaitFor(agent)
  .ExcludeFromManifest();

builder.Build().Run();
#pragma warning restore CS0618 // Type or member is obsolete