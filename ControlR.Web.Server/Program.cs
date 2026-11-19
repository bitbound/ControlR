using ControlR.Libraries.WebSocketRelay.Common.Extensions;
using ControlR.Web.Client.Components.Layout;
using ControlR.Web.Server.Components;
using ControlR.Web.Server.Components.Account;
using ControlR.Web.Server.Middleware;
using ControlR.Web.Server.Startup;
using ControlR.Web.ServiceDefaults;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Scalar.AspNetCore;
using System.Reflection;
using ControlR.Web.Server.EndpointFilters;

var isOpenApiBuild = Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";
var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSystemd();

await builder.AddControlrServer(isOpenApiBuild);

var appOptions = builder.Configuration
  .GetSection(AppOptions.SectionKey)
  .Get<AppOptions>() ?? new AppOptions();

var app = builder.Build();

app.UseForwardedHeaders();

if (appOptions.UseHttpLogging)
{
  app.UseWhen(
    ctx => !ctx.Request.Path.StartsWithSegments("/health"),
    appBuilder => appBuilder.UseHttpLogging());
}

app.MapDefaultEndpoints();

if (appOptions.EnableScalarUi)
{
  var versionDescriptions = app.DescribeApiVersions();
  app
    .MapScalarApiReference(options =>
    {
      foreach (var version in versionDescriptions)
      {
        options.AddDocument(version.GroupName.ToLowerInvariant(), version.GroupName);
      }
    })
    .WithDocumentPerVersion();

  app
    .MapOpenApi()
    .WithDocumentPerVersion();
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
  app.UseWebAssemblyDebugging();
  app.UseMigrationsEndPoint();
}
else
{
  app.UseHttpsRedirection();
  app.UseExceptionHandler();
  app.UseHsts();
}

// Errors that never reach a controller, such as an unmatched route or a missing credential, leave
// the pipeline with a status code and no body.
app.UseMiddleware<ApiProblemDetailsMiddleware>();

// Agent and Assist payloads are copied into the published wwwroot after dotnet publish has produced the
// static asset routes, so they reach the server with no route of their own. The agent executable and the
// Linux Flash Assist app end in .Installer and .Assist, which no content type provider maps, so an agent
// updating against a running server got a 404 for bytes that were on disk. Serving the folder as its own
// path makes a file that exists a file that downloads. ServeUnknownFileTypes keeps a payload name added
// later from failing the same silent way.
var downloadsContentTypeProvider = new FileExtensionContentTypeProvider();
downloadsContentTypeProvider.Mappings[".Installer"] = "application/octet-stream";
downloadsContentTypeProvider.Mappings[".Assist"] = "application/octet-stream";

var downloadsRoot = Path.Combine(builder.Environment.WebRootPath, "downloads");
if (Directory.Exists(downloadsRoot))
{
  app.UseStaticFiles(new StaticFileOptions
  {
    FileProvider = new PhysicalFileProvider(downloadsRoot),
    RequestPath = "/downloads",
    ContentTypeProvider = downloadsContentTypeProvider,
    ServeUnknownFileTypes = true
  });
}

app.MapStaticAssets();
app.UseStaticFiles();

app.UseStaticFiles(new StaticFileOptions
{
  FileProvider = new PhysicalFileProvider(
    Path.Combine(builder.Environment.ContentRootPath, "novnc")),
  RequestPath = "/novnc",
  ServeUnknownFileTypes = true,
});

app.MapHub<AgentHub>(AppConstants.AgentHubPath);

app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<RequirePasswordChangeMiddleware>();
app.UseAuthorization();
app.UseAntiforgery();

app.MapWebSocketRelay();

// Configure output cache - must be before any middleware that generates response
app.UseOutputCache();

app.MapControllers();

if (appOptions.EnableInteractiveBearerLogin || isOpenApiBuild)
{
  var authGroup = app
    .MapGroup(HttpConstants.Internal.AuthEndpoint)
    .WithGroupName(OpenApiConstants.InternalGroupName)
    .WithTags("Auth");

  authGroup
    .MapIdentityApi<AppUser>()
    .AddEndpointFilter<IEndpointConventionBuilder, IdentityApiRegisterFilter>();
}

app.UseWhen(
  ctx => !ctx.Request.Path.StartsWithSegments("/api"),
  _ =>
  {
    app.MapRazorComponents<App>()
      .AddInteractiveWebAssemblyRenderMode()
      .AddAdditionalAssemblies(typeof(MainLayout).Assembly);
  });

app
  .MapAdditionalIdentityEndpoints()
  .WithGroupName(OpenApiConstants.InternalGroupName)
  .WithTags("Account");

app.MapHub<ViewerHub>(AppConstants.ViewerHubPath);
app.MapHub<AssistHub>(AppConstants.AssistHubPath);

if (appOptions.UseInMemoryDatabase)
{
  await app.EnsureDatabaseCreated();
}
else
{
  await app.ApplyMigrations();
  await app.SetAllDevicesOffline();
  await app.SetAllUsersOffline();
}

await app.BootstrapAdminUser();
await app.BootstrapServerServiceAccount();

app.LogOidcConfigurationWarnings();

await app.RunAsync();