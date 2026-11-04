using ControlR.ApiClient;
using ControlR.Mcp;
using ControlR.Mcp.Logging;
using ControlR.Mcp.Tools;

if (!ControlRHubConfig.TryCreate(out var config, out var startupError))
{
  // Nothing else runs. A server that cannot reach a hub would only turn one clear startup failure
  // into a stream of tool errors.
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

using var fileLogger = new FileLoggerProvider(logDirectory);

builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.AddProvider(fileLogger);

builder.Services.AddSingleton(config);

builder.Services.AddControlrApiClient(
  options =>
  {
    options.BaseUrl = config.BaseUrl;
    options.PersonalAccessToken = config.PersonalAccessToken;
  },
  // exec_pwsh can wait five minutes for a command, which is longer than the default HttpClient
  // timeout, so a long run would otherwise be cut off before the server reports it as timed out.
  clientBuilder => clientBuilder.ConfigureHttpClient(client => client.Timeout = TimeSpan.FromMinutes(5)));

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
    fileLogger.FilePath ?? "no file (the log directory could not be created)");

await host.RunAsync();
return 0;
