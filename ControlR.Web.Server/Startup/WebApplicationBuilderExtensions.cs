using ControlR.Web.ServiceDefaults;
using ControlR.Libraries.Shared.Services.Buffers;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.FileProviders;
using MudBlazor.Services;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Components.Account;
using ControlR.Web.Server.Constants;
using ControlR.Libraries.WebSocketRelay.Common.Extensions;
using ControlR.Web.Server.Services.Users;
using ControlR.Web.Server.Services.WebRtc;
using ControlR.WebRtc.Turn;
using ControlR.Web.Server.Services.Tenants;
using ControlR.Web.Server.Services.LogonTokens;
using ControlR.Web.Client.Services;
using Microsoft.AspNetCore.Http.Features;
using ControlR.Web.Server.Services.AgentAuthentication;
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

    builder.Configuration.AddEnvironmentVariables("ControlR_");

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

    builder.Services.Configure<OidcOptions>(
      builder.Configuration.GetSection(OidcOptions.SectionKey));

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

    builder.Services.Configure<WebRtcOptions>(
      builder.Configuration.GetSection(WebRtcOptions.SectionKey));

    // Out-of-range mint lifetimes would silently degrade every credential fetch to the static
    // servers, so the misconfiguration fails here instead, at startup. Only a configured secret
    // consumes the value, and the window is wider than the mint's 1 s protocol floor: a client
    // on a real network must finish ICE gathering and the Allocate round trip inside the
    // credential's life.
    var webRtcOptions = builder.Configuration
      .GetSection(WebRtcOptions.SectionKey)
      .Get<WebRtcOptions>() ?? new WebRtcOptions();

    if (!string.IsNullOrWhiteSpace(webRtcOptions.TurnSecret)
        && (webRtcOptions.TurnCredentialLifetime < WebRtcOptions.MinConfiguredCredentialLifetime
            || webRtcOptions.TurnCredentialLifetime > TurnLongTermCredentials.MaxLifetime))
    {
      throw new InvalidOperationException(
          $"WebRtc:TurnCredentialLifetime must be between {WebRtcOptions.MinConfiguredCredentialLifetime} and {TurnLongTermCredentials.MaxLifetime} when WebRtc:TurnSecret is set.");
    }

    var appOptions = builder.Configuration
      .GetSection(AppOptions.SectionKey)
      .Get<AppOptions>() ?? new AppOptions();

    var oidcOptions = builder.Configuration
      .GetSection(OidcOptions.SectionKey)
      .Get<OidcOptions>() ?? new OidcOptions();

    var developerOptions = builder.Configuration
      .GetSection(DeveloperOptions.SectionKey)
      .Get<DeveloperOptions>() ?? new DeveloperOptions();

    if (developerOptions.AllowAgentsToSelfBootstrap == true)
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
    if (experimentalFeatures?.AnyEnabled() == true)
    {
      Console.WriteLine(
        "ExperimentalFeatures: one or more incomplete features are enabled. " +
        "Experimental features may not work yet and are not a supported production configuration. " +
        "Enable them only to try or develop the feature.");
    }

    if (PublicBaseUrlValidator.TryNormalize(appOptions.PublicBaseUrl, out var publicBaseUrlRejection) is null)
    {
      Console.WriteLine(
        $"AppOptions:PublicBaseUrl cannot be used as the origin for links this server sends out, because " +
        $"{publicBaseUrlRejection}. Links in account emails, device access URLs, and tenant invites will be " +
        "refused until it is set to this server's public URL. VNC session requests are refused for the same " +
        "reason, because the device would otherwise be aimed at an address this server cannot vouch for.");
    }

    builder.AddControlrLogging();

    if (!builder.Environment.IsEnvironment("Testing"))
    {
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

    builder.Services.AddMudServices();

    builder.Services
      .AddRazorComponents()
      .AddInteractiveWebAssemblyComponents()
      .AddAuthenticationStateSerialization();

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

      options.AddPolicy(
        IceServersRateLimitPolicy.PolicyName,
        IceServersRateLimitPolicy.Create());

      options.AddPolicy(
        ScriptResultIntakeRateLimitPolicy.PolicyName,
        ScriptResultIntakeRateLimitPolicy.Create());
    });

    // A hub method gets no endpoint, so the attribute-based policies above cannot reach it. Assist
    // session creation acquires from this limiter itself. The container owns disposal.
    builder.Services.AddSingleton(
      _ => PartitionedRateLimiter.Create(AssistSessionCreateRateLimitPolicy.Create()));

    // Authentication must register first. Identity replaces the application cookie's Events,
    // and the cookie event handlers in AddControlrAuthorization have to be configured after that.
    builder.AddControlrAuthentication(appOptions, oidcOptions);
    builder.AddControlrAuthorization(appOptions);

    builder.AddControlrDataProtection();

    // Redis is optional. Nothing at all registers when RedisOptions:Enabled is false, so the
    // server starts with no Redis present.
    builder.AddControlrRedis();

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

    await builder.AddControlrForwardedHeaders(appOptions);

    builder.AddControlrHttpLogging(appOptions);


    builder.Services.AddSingleton<IEmailSender<AppUser>, IdentityEmailSender>();

    builder.Services.AddOutputCache();
    builder.Services.AddMemoryCache();
    builder.Services.AddLazyInjection();
    builder.Services.AddHttpContextAccessor();
    builder.Services.AddSingleton<IPublicUrlProvider, PublicUrlProvider>();
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddHttpClient<ICloudflareTurnApi, CloudflareTurnApi>(client =>
    {
      client.BaseAddress = new Uri(CloudflareTurnApi.BaseUrl);
    });
    builder.Services.AddScoped<IIceServerProvider, IceServerProvider>();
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
    builder.Services.AddSingleton<LogonTokenCleanupBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<LogonTokenCleanupBackgroundService>());
    builder.Services.AddSingleton<AuditLogCleanupBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<AuditLogCleanupBackgroundService>());
    builder.Services.AddSingleton<PatScopeTrimBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<PatScopeTrimBackgroundService>());
    builder.Services.AddSingleton<ServiceAccountCredentialCleanupBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ServiceAccountCredentialCleanupBackgroundService>());
    builder.Services.AddSingleton<ScriptRunCleanupBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ScriptRunCleanupBackgroundService>());
    builder.Services.AddSingleton<ScriptScheduleBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ScriptScheduleBackgroundService>());
    builder.Services.AddSingleton<IAssistSessionCache, AssistSessionCache>();
    builder.Services.AddSingleton<IAssistJoinAttemptTracker, AssistJoinAttemptTracker>();
    builder.Services.AddSingleton<WebRtcSessionRegistry>();
    builder.Services.AddSingleton<AssistSessionCleanupBackgroundService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<AssistSessionCleanupBackgroundService>());
    builder.Services.AddScoped<IAppDbSession, AppDbSession>();
    builder.Services.AddScoped<IAgentInstallerKeyManager, AgentInstallerKeyManager>();
    builder.Services.AddScoped<IAgentEnrollmentCoordinator, AgentEnrollmentCoordinator>();
    builder.Services.AddScoped<IInstallerKeyUninstaller, InstallerKeyUninstaller>();
    builder.Services.AddScoped<IAgentVersionProvider, AgentVersionProvider>();
    builder.Services.AddScoped<IReleaseNotesProvider, ReleaseNotesProvider>();
    builder.Services.AddScoped<IPasswordManager, PasswordManager>();
    builder.Services.AddScoped<IPersonalAccessTokenManager, PersonalAccessTokenManager>();
    builder.Services.AddScoped<IPasswordHasher<string>, PasswordHasher<string>>();
    builder.Services.AddHybridCache();
    builder.Services.AddSingleton<IDeviceConnectionSource, DeviceRowConnectionSource>();
    builder.Services.AddSingleton<IDeviceConnectionRegistry, HybridCacheDeviceConnectionRegistry>();
    builder.Services.AddScoped<IDeviceManager, DeviceManager>();
    builder.Services.AddScoped<IAgentAuthenticationManager, AgentAuthenticationManager>();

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
    builder.Services.AddSingleton<ISsoStatusProvider>(
      new SsoStatusProvider(OidcConfigurationRules.IsConfigured(oidcOptions)));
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