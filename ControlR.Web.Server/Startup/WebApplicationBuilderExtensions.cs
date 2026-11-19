using ControlR.Web.ServiceDefaults;
using ControlR.Libraries.DataRedaction;
using ControlR.Libraries.Serilog;
using ControlR.Libraries.Shared.Services.Buffers;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.FileProviders;
using MudBlazor.Services;
using ControlR.Web.Server.Components.Account;
using ControlR.Web.Server.Constants;
using ControlR.Libraries.WebSocketRelay.Common.Extensions;
using ControlR.Web.Server.Services.Users;
using ControlR.Web.Server.Services.Tenants;
using ControlR.Web.Server.Services.LogonTokens;
using ControlR.Web.Client.Services;
using Microsoft.AspNetCore.Http.Features;
using ControlR.Web.Server.Services.AgentHeartbeat;
using ControlR.Web.Server.Services.AgentInstaller;
using ControlR.Web.Server.Services.Assist;
using ControlR.Web.Server.Services.Authorization;
using ControlR.Web.Server.Services.DeviceFileSystem;
using ControlR.Web.Server.Services.DeviceManagement;
using ControlR.Web.Server.Services.Pwsh;
using ControlR.Libraries.Shared.Services.Locks;
using System.Globalization;
using System.Threading.RateLimiting;
using ControlR.Libraries.Shared.Services.Encryption;
using ControlR.Web.Server.Services.Settings;
using ControlR.Web.Server.Services.Scripts;
using ControlR.Web.Server.ExceptionHandlers;
using Microsoft.AspNetCore.SignalR;

namespace ControlR.Web.Server.Startup;

public static class WebApplicationBuilderExtensions
{
  public static async Task<IHostApplicationBuilder> AddControlrServer(
    this IHostApplicationBuilder builder,
    bool isOpenApiBuild)
  {
    if (isOpenApiBuild)
    {
      var inMemoryData = new Dictionary<string, string?>
      {
        { "AppOptions:UseInMemoryDatabase", "true" },
        { "AppOptions:InMemoryDatabaseName", "ControlR" }
      };
      builder.Configuration.AddInMemoryCollection(inMemoryData);
    }

    // Add environment variables ton configuration.
    builder.Configuration.AddEnvironmentVariables("ControlR_");

    // If enabled, add configuration provider for Docker secrets.
    var enableDockerSecrets = builder.Configuration
      .GetSection(AppOptions.SectionKey)
      .GetValue<bool>(nameof(AppOptions.EnableDockerSecrets));

    if (enableDockerSecrets)
    {

      if (OperatingSystem.IsWindows())
      {
        throw new PlatformNotSupportedException("Docker secrets configuration provider is not supported on Windows.");
      }

      builder.Configuration.AddKeyPerFile(
        directoryPath: "/run/secrets",
        optional: false,
        reloadOnChange: true);
    }

    builder.Services.Configure<AppOptions>(
      builder.Configuration.GetSection(AppOptions.SectionKey));

    builder.Services.Configure<AspireDashboardOptions>(
      builder.Configuration.GetSection(AspireDashboardOptions.SectionKey));

    builder.Services.Configure<ServerLifecycleOptions>(
      builder.Configuration.GetSection(ServerLifecycleOptions.SectionKey));

    builder.Services.Configure<DeveloperOptions>(
      builder.Configuration.GetSection(DeveloperOptions.SectionKey));

    builder.Services.Configure<ExperimentalFeatures>(
      builder.Configuration.GetSection(ExperimentalFeatures.SectionKey));

    builder.Services.Configure<BootstrapOptions>(
      builder.Configuration.GetSection(BootstrapOptions.SectionKey));

    builder.Services.Configure<ServerLoggingOptions>(
      builder.Configuration.GetSection(ServerLoggingOptions.SectionKey));

    var appOptions = builder.Configuration
      .GetSection(AppOptions.SectionKey)
      .Get<AppOptions>() ?? new AppOptions();

    if (builder.Configuration
          .GetSection(DeveloperOptions.SectionKey)
          .Get<DeveloperOptions>()?.AllowAgentsToSelfBootstrap == true)
    {
      Console.WriteLine(
        "DeveloperOptions:AllowAgentsToSelfBootstrap is enabled. Agents can register without an installer " +
        "key, which drops the requirement that a device prove it holds the key already stored for it. " +
        "This setting is for development and load testing only and must not be enabled on a server that " +
        "users can reach.");
    }

    var experimentalFeatures = builder.Configuration
      .GetSection(ExperimentalFeatures.SectionKey)
      .Get<ExperimentalFeatures>();
    if (experimentalFeatures?.EnableScripting == true || experimentalFeatures?.EnableFlashAssist == true)
    {
      Console.WriteLine(
        "ExperimentalFeatures: an incomplete feature is enabled (EnableScripting or EnableFlashAssist). " +
        "Experimental features may not work yet and are not a supported production configuration. " +
        "Enable them only to try or develop the feature.");
    }

    if (PublicBaseUrlValidator.TryNormalize(appOptions.PublicBaseUrl, out var publicBaseUrlRejection) is null)
    {
      Console.WriteLine(
        $"AppOptions:PublicBaseUrl cannot be used as the origin for links this server sends out, because " +
        $"{publicBaseUrlRejection}. Links in account emails, device access URLs, and tenant invites will be " +
        "refused until it is set to this server's public URL.");
    }

    // Configure logging.
    builder.Logging.AddConfiguration(builder.Configuration.GetSection("Logging"));
    builder.Services.AddStarRedactor();

    // The file sink has to reach the disk through the Microsoft.Extensions.Logging pipeline, which is
    // what BootstrapSerilog does. UseSerilog() instead would replace ILoggerFactory, and the option
    // values that AddStarRedactor classifies would be written to disk in the clear.
    var serverLoggingOptions = builder.Configuration
      .GetSection(ServerLoggingOptions.SectionKey)
      .Get<ServerLoggingOptions>() ?? new ServerLoggingOptions();

    if (!string.IsNullOrWhiteSpace(serverLoggingOptions.LogDirectory))
    {
      // ASP.NET Core already writes every log event to the console, so the shared console sink is
      // turned off to keep each event on stdout exactly once.
      builder.Services.BootstrapSerilog(
        builder.Configuration,
        Path.Combine(serverLoggingOptions.LogDirectory, "LogFile.log"),
        serverLoggingOptions.LogRetention,
        writeConsoleSink: false);
    }

    if (!builder.Environment.IsEnvironment("Testing"))
    {
      // Add telemetry.
      builder.AddServiceDefaults(
        ServiceNames.Controlr, 
        useServiceDiscovery: true,
        configureTracing: tracing =>
        {
          tracing.AddSource(DefaultActivitySource.SourceName);
        });
    }
    else
    {
      builder.AddDefaultHealthChecks();
    }

    if (appOptions.UseInMemoryDatabase)
    {
      builder.AddControlrInMemoryDb(appOptions);
    }
    else
    {
      builder.AddControlrPostgresDb(appOptions);
    }

    builder.Services.AddDatabaseDeveloperPageExceptionFilter();

    // Add MudBlazor services
    builder.Services.AddMudServices();

    // Add components.
    builder.Services
      .AddRazorComponents()
      .AddInteractiveWebAssemblyComponents()
      .AddAuthenticationStateSerialization();

    // Add API services.
    builder.Services.Configure<FormOptions>(options =>
    {
      if (appOptions.MaxFileTransferSize <= 0)
      {
        options.MultipartBodyLengthLimit = long.MaxValue;
      }
      else
      {
        options.MultipartBodyLengthLimit = appOptions.MaxFileTransferSize;
      }
    });

    // Registering the table here means a response the pipeline writes is titled exactly like one a
    // controller writes, including the errors that never reach an action.
    builder.Services.AddProblemDetails(V1ProblemTitles.ConfigureProblemDetails);
    builder.Services.AddExceptionHandler<ApiExceptionHandler>();
    builder.Services.AddExceptionHandler<UiExceptionHandler>();

    builder.AddControlrOpenApi();

    builder.Services.AddCors(options =>
    {
      if (appOptions.EnableCors && appOptions.CorsAllowedOrigins is { Length: > 0 } origins)
      {
        options.AddDefaultPolicy(policy =>
        {
          policy.WithOrigins(origins)
                .AllowAnyHeader()
                .AllowAnyMethod()
                .AllowCredentials();
        });
      }
    });

    builder.Services.AddRateLimiter(options =>
    {
      options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

      options.OnRejected = (context, cancellationToken) =>
      {
        var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfterValue)
          ? Math.Ceiling(retryAfterValue.TotalSeconds).ToString(CultureInfo.InvariantCulture)
          : null;

        if (!string.IsNullOrWhiteSpace(retryAfter))
        {
          context.HttpContext.Response.Headers.RetryAfter = retryAfter;
        }

        return ValueTask.CompletedTask;
      };

      options.AddPolicy(
        AnonymousAuthRateLimitPolicy.PolicyName,
        AnonymousAuthRateLimitPolicy.Create());
    });

    // A hub method gets no endpoint, so the attribute-based policies above cannot reach it. Assist
    // session creation acquires from this limiter itself. The container owns disposal.
    builder.Services.AddSingleton(
      _ => PartitionedRateLimiter.Create(AssistSessionCreateRateLimitPolicy.Create()));

    // Add authn/authz services.
    // Authentication must register first. Identity replaces the application cookie's Events,
    // and the cookie event handlers in AddControlrAuthorization have to be configured after that.
    builder.AddControlrAuthentication(appOptions);
    builder.AddControlrAuthorization();

    // Configure DataProtection.
    builder.AddControlrDataProtection();

    // Redis is optional. Nothing at all registers when RedisOptions:Enabled is false, so the
    // server starts with no Redis present.
    builder.AddControlrRedis();

    // Add SignalR.
    builder.Services
      .AddSignalR(options =>
      {
        options.EnableDetailedErrors = appOptions.EnableSignalrDetailedErrors;
        options.MaximumReceiveMessageSize = AppConstants.MaxHubReceiveMessageSize;
        options.MaximumParallelInvocationsPerClient = 2;
        options.AddFilter<ViewerHubTraceFilter>();
      })
      .AddMessagePackProtocol()
      .AddJsonProtocol(options => { options.PayloadSerializerOptions.PropertyNameCaseInsensitive = true; });

    // Add forwarded headers.
    await builder.AddControlrForwardedHeaders(appOptions);

    builder.AddControlrHttpLogging(appOptions);

    // Add other services.

    builder.Services.AddSingleton<IEmailSender<AppUser>, IdentityEmailSender>();

    builder.Services.AddOutputCache();
    builder.Services.AddMemoryCache();
    builder.Services.AddLazyInjection();
    builder.Services.AddHttpContextAccessor();
    builder.Services.AddSingleton<IPublicUrlProvider, PublicUrlProvider>();
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<IFileProvider>(new PhysicalFileProvider(builder.Environment.ContentRootPath));
    builder.Services.AddSingleton<IMemoryProvider, MemoryProvider>();
    builder.Services.AddSingleton<IRetryer, Retryer>();
    builder.Services.AddSingleton<IWaiter, Waiter>();
    builder.Services.AddScoped<IServerStatsProvider, ServerStatsProvider>();
    builder.Services.AddSingleton<IPublicRegistrationBootstrapGate, PublicRegistrationBootstrapGate>();
    builder.Services.AddSingleton<EmailSender>();
    builder.Services.AddSingleton<IEmailSender>(sp => sp.GetRequiredService<EmailSender>());
    builder.Services.AddSingleton<IControlrEmailSender>(sp => sp.GetRequiredService<EmailSender>());
    builder.Services.AddSingleton<IHubStreamStore, HubStreamStore>();
    builder.Services.AddSingleton<IEd25519KeyProvider, Ed25519KeyProvider>();
    builder.Services.AddWebSocketRelay(options =>
    {
      options.RequireAuthenticationForRequester = true;
    });
    builder.Services.AddScoped<ILogonTokenProvider, LogonTokenProvider>();
    builder.Services.AddScoped<ILogonTokenScopeService, LogonTokenScopeService>();
    builder.Services.AddSingleton<AgentInstallerKeyUsageCleanupBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<AgentInstallerKeyUsageCleanupBackgroundService>());
    builder.Services.AddSingleton<ExternalUserCleanupBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ExternalUserCleanupBackgroundService>());
    builder.Services.AddSingleton<LogonTokenCleanupBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<LogonTokenCleanupBackgroundService>());
    builder.Services.AddSingleton<AuthorizationChangeLogCleanupBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<AuthorizationChangeLogCleanupBackgroundService>());
    builder.Services.AddSingleton<PatScopeTrimBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<PatScopeTrimBackgroundService>());
    builder.Services.AddSingleton<ServiceAccountCredentialCleanupBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ServiceAccountCredentialCleanupBackgroundService>());
    builder.Services.AddSingleton<ScriptScheduleBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ScriptScheduleBackgroundService>());
    builder.Services.AddSingleton<IAssistSessionCache, AssistSessionCache>();
    builder.Services.AddSingleton<IAssistJoinAttemptTracker, AssistJoinAttemptTracker>();
    builder.Services.AddSingleton<AssistSessionCleanupBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<AssistSessionCleanupBackgroundService>());
    builder.Services.AddScoped<IAgentInstallerKeyManager, AgentInstallerKeyManager>();
    builder.Services.AddScoped<IAgentVersionProvider, AgentVersionProvider>();
    builder.Services.AddScoped<IReleaseNotesProvider, ReleaseNotesProvider>();
    builder.Services.AddScoped<IPasswordManager, PasswordManager>();
    builder.Services.AddScoped<IPersonalAccessTokenManager, PersonalAccessTokenManager>();
    builder.Services.AddScoped<IPasswordHasher<string>, PasswordHasher<string>>();
    builder.Services.AddHybridCache();
    builder.Services.AddSingleton<IDeviceConnectionSource, DeviceRowConnectionSource>();
    builder.Services.AddSingleton<IDeviceConnectionRegistry, HybridCacheDeviceConnectionRegistry>();
    builder.Services.AddScoped<IDeviceManager, DeviceManager>();

    // Both the hub and the sink take the queue, so it cannot be transient.
    builder.Services.AddSingleton<IAgentHeartbeatQueue, AgentHeartbeatQueue>();
    builder.Services.AddSingleton<AgentHeartbeatSink>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<AgentHeartbeatSink>());

    builder.Services.AddScoped<IDeviceFileSystemService, DeviceFileSystemService>();
    builder.Services.AddScoped<IDevicePwshDispatcher, DevicePwshDispatcher>();
    builder.Services.AddScoped<IScriptLibraryAccess, ScriptLibraryAccess>();
    builder.Services.AddSingleton<IScriptScheduleTargetResolver, ScriptScheduleTargetResolver>();
    builder.Services.AddSingleton<IScriptScheduleRunner, ScriptScheduleRunner>();
    builder.Services.AddScoped<IEffectiveUserPreferencesResolver, EffectiveUserPreferencesResolver>();
    builder.Services.AddScoped<IUserPreferencesManager, UserPreferencesManager>();
    builder.Services.AddScoped<ITenantSettingsManager, TenantSettingsManager>();
    builder.Services.AddScoped<ITenantProvisioningService, TenantProvisioningService>();
    builder.Services.AddScoped<IUserPreferencesProvider>(services => services.GetRequiredService<IUserPreferencesManager>());
    builder.Services.AddScoped<IUserStorageManager, UserStorageManager>();
    builder.Services.AddScoped<IPublicServerSettingsProvider, PublicServerSettingsProviderServer>();
    builder.Services.AddScoped<ITenantInvitesProvider, TenantInvitesProvider>();
    builder.Services.AddScoped<IServiceAccountManager, ServiceAccountManager>();
    builder.Services.AddScoped<IDeviceGroupManager, DeviceGroupManager>();
    builder.Services.AddScoped<ICustomerManager, CustomerManager>();
    builder.Services.AddScoped<IUserGroupManager, UserGroupManager>();
    builder.Services.AddScoped<IPermissionAssignmentManager, PermissionAssignmentManager>();
    builder.Services.AddScoped<IPermissionAssignmentSeeder, PermissionAssignmentSeeder>();
    builder.Services.AddSingleton<IAsyncLock, KeyedLock>();

    return builder;
  }
}