using System.Globalization;
using Bitbound.SimpleMessenger;
using ControlR.ApiClient;
using ControlR.Libraries.Api.Contracts.Hubs;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Libraries.Shared.Services.FileSystem;
using ControlR.Libraries.Shared.Services.Logging;
using ControlR.Libraries.Signalr.Client.Extensions;
using ControlR.Libraries.Viewer.Common.Services;
using ControlR.Mcp;
using ControlR.Mcp.Tools;

if (!ControlRHubConfig.TryCreate(out var config, out var startupError))
{
  // A server that cannot reach a hub would only turn one clear startup failure into a stream of
  // tool errors.
  await Console.Error.WriteLineAsync($"controlr-mcp: {startupError}");
  return 1;
}

var builder = Host.CreateApplicationBuilder(args);

// The stdio transport owns stdout for JSON-RPC framing, so console logging is diverted to stderr and
// the detailed trail goes to a file the caller can read after the process is gone.
var logDirectory = Path.Combine(
  Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
  "controlr-mcp",
  "logs");

Func<string> logPathFactory =
  () => Path.Combine(logDirectory, $"controlr-mcp-{DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.log");

builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.AddProvider(
  new FileLoggerProvider(
    (typeof(Program).Assembly.GetName().Version
      ?? throw new InvalidOperationException("The controlr-mcp assembly carries no version.")).ToString(),
    logPathFactory,
    TimeSpan.FromDays(7)));

builder.Services.AddSingleton(config);
builder.Services.AddSingleton<IFileSystem, FileSystem>();
builder.Services.AddSingleton<IMessenger, WeakReferenceMessenger>();

builder.Services.AddControlrApiClient(
  options =>
  {
    options.BaseUrl = config.BaseUrl;
    options.PersonalAccessToken = config.PersonalAccessToken;
  },
  // exec_pwsh waits on the server for up to 300 seconds for a command. The client timeout sits
  // above that ceiling so a command at the cap is answered by the server's timedOut payload
  // instead of being cancelled here as a client-side exception.
  clientBuilder => clientBuilder.ConfigureHttpClient(client => client.Timeout = TimeSpan.FromMinutes(6)));

builder.Services.AddStronglyTypedSignalrClient<IViewerHub, IViewerHubClient, ViewerHubClient>(ServiceLifetime.Singleton);
builder.Services.AddSingleton<ViewerHubConnection>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ViewerHubConnection>());

builder.Services
  .AddMcpServer()
  .WithTools<DeviceTools>()
  .WithTools<DeviceFileSystemTools>()
  .WithStdioServerTransport();

var host = builder.Build();

host.Services
  .GetRequiredService<ILogger<Program>>()
  .LogInformation(
    "controlr-mcp starting against {BaseUrl}. Logging to {LogFile}.",
    config.BaseUrl,
    logPathFactory());

await host.RunAsync();
return 0;
