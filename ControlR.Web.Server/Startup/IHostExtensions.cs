using System.Security.Claims;
using ControlR.Libraries.Shared.Helpers;

namespace ControlR.Web.Server.Startup;

public static class HostExtensions
{
  public static async Task ApplyMigrations(this IHost host)
  {
    await using var scope = host.Services.CreateAsyncScope();
    await using var context = scope.ServiceProvider.GetRequiredService<AppDb>();
    if (context.Database.IsRelational())
    {
      await context.Database.MigrateAsync();
    }
  }

  public static async Task BootstrapAdminUser(this IHost host)
  {
    await using var scope = host.Services.CreateAsyncScope();
    var sp = scope.ServiceProvider;

    var appLifetime = sp.GetRequiredService<IHostApplicationLifetime>();
    var bootstrapOptions = sp.GetRequiredService<IOptions<BootstrapOptions>>();
    var options = bootstrapOptions.Value;

    var isEmailSet = !string.IsNullOrWhiteSpace(options.AdminEmail);
    var isPasswordSet = !string.IsNullOrWhiteSpace(options.AdminPassword);

    var logger = sp.GetRequiredService<ILogger<Program>>();

    if (!isEmailSet && !isPasswordSet)
    {
      logger.LogInformation("Bootstrap admin user skipped: Neither AdminEmail nor AdminPassword configured.");
      return;
    }

    if (!isEmailSet || !isPasswordSet)
    {
      logger.LogError(
        "Bootstrap admin configuration incomplete. AdminEmail configured: {EmailIsSet}, AdminPassword configured: {PasswordIsSet}. Both must be set.",
        isEmailSet,
        isPasswordSet);
      throw new InvalidOperationException(
        "Bootstrap admin configuration is incomplete: Both AdminEmail and AdminPassword must be configured.");
    }

    // To satisfy the compiler's null tracking.
    Guard.IsNotNullOrWhiteSpace(options.AdminEmail, nameof(options.AdminEmail));
    Guard.IsNotNullOrWhiteSpace(options.AdminPassword, nameof(options.AdminPassword));

    await using var context = sp.GetRequiredService<AppDb>();

    // SCALE-OUT: Non-transactional check-then-act. In a multi-instance deployment,
    // two instances could both pass AnyAsync() and both attempt CreateAsync,
    // causing a unique constraint failure on the second. Wrap in a database
    // transaction with unique-violation handling when scale-out is needed.
    if (await context.Users.AnyAsync())
    {
      logger.LogInformation("Bootstrap skipped: Users already exist.");
      return;
    }

    var userManager = sp.GetRequiredService<UserManager<AppUser>>();
    var userStore = sp.GetRequiredService<IUserStore<AppUser>>();

    var user = new AppUser();
    var tenant = new Tenant();
    user.Tenant = tenant;

    await userStore.SetUserNameAsync(user, options.AdminEmail, appLifetime.ApplicationStopping);

    if (userStore is not IUserEmailStore<AppUser> emailStore)
    {
      logger.LogError("User store does not implement IUserEmailStore<AppUser>.");
      return;
    }

    await emailStore.SetEmailAsync(user, options.AdminEmail, appLifetime.ApplicationStopping);

    var identityResult = await userManager.CreateAsync(user, options.AdminPassword);
    if (!identityResult.Succeeded)
    {
      foreach (var error in identityResult.Errors)
      {
        logger.LogError(
          "Bootstrap user creation error. Code: {Code}. Description: {Description}",
          error.Code,
          error.Description);
      }
      return;
    }

    logger.LogInformation("Bootstrap admin user created: {Email}.", options.AdminEmail);

    var seeder = sp.GetRequiredService<IPermissionAssignmentSeeder>();
    await seeder.SeedAssignments(
      user.Id,
      user.TenantId,
      [
        PermissionPresets.ServerAdministrator,
        PermissionPresets.TenantAdministrator,
        PermissionPresets.DeviceSuperUser,
        PermissionPresets.AgentInstaller,
        PermissionPresets.InstallerKeyManager,
      ]);
    await seeder.SeedUserBaseline(user.Id, user.TenantId);

    var claimResult = await userManager.AddClaimsAsync(user, [
      new Claim(UserClaimTypes.UserId, $"{user.Id}"),
      new Claim(UserClaimTypes.TenantId, $"{user.TenantId}")
    ]);
    if (!claimResult.Succeeded)
    {
      foreach (var error in claimResult.Errors)
      {
        logger.LogError(
          "Bootstrap claim assignment error. Code: {Code}. Description: {Description}",
          error.Code,
          error.Description);
      }
      throw new InvalidOperationException($"Bootstrap admin claim assignment failed: {string.Join("; ", claimResult.Errors.Select(e => e.Description))}");
    }

    var emailConfirmationCode = await userManager.GenerateEmailConfirmationTokenAsync(user);
    var confirmResult = await userManager.ConfirmEmailAsync(user, emailConfirmationCode);
    if (!confirmResult.Succeeded)
    {
      foreach (var error in confirmResult.Errors)
      {
        logger.LogError(
          "Bootstrap email confirmation error. Code: {Code}. Description: {Description}",
          error.Code,
          error.Description);
      }
      throw new InvalidOperationException($"Bootstrap admin email confirmation failed: {string.Join("; ", confirmResult.Errors.Select(e => e.Description))}");
    }

    if (options.AdminPatTokenId is null || string.IsNullOrWhiteSpace(options.AdminPatSecret))
    {
      logger.LogInformation("Bootstrap admin PAT creation skipped: AdminPatTokenId and AdminPatSecret must both be set.");
    }
    else
    {
      var patManager = sp.GetRequiredService<IPersonalAccessTokenManager>();
      var patResult = await patManager.CreateTokenWithKey(
        options.AdminPatTokenId.Value,
        options.AdminPatSecret,
        "Bootstrap Admin PAT",
        user.Id,
        PersonalAccessTokenPermissionMode.InheritOwner);

      if (!patResult.IsSuccess)
      {
        logger.LogError(patResult.Exception, "Failed to create bootstrap PAT: {Error}", patResult.Reason);
        throw new InvalidOperationException($"Bootstrap PAT creation failed: {patResult.Reason}");
      }
    }

    logger.LogInformation("Bootstrap admin user setup completed successfully.");
  }

  /// <summary>
  /// Bootstraps the server-scoped service account described by <see cref="BootstrapOptions"/>
  /// (ServerServiceAccountName/TokenId/TokenSecret). No-op when unconfigured; throws on partial
  /// configuration. Safe to call on every startup: creation is skipped when the named account
  /// already exists.
  /// </summary>
  public static async Task BootstrapServerServiceAccount(this IHost host, CancellationToken cancellationToken = default)
  {
    await using var scope = host.Services.CreateAsyncScope();
    var sp = scope.ServiceProvider;

    var logger = sp.GetRequiredService<ILogger<Program>>();
    var serviceAccountManager = sp.GetRequiredService<IServiceAccountManager>();

    var result = await serviceAccountManager.BootstrapServerServiceAccount(cancellationToken);
    if (!result.IsSuccess)
    {
      logger.LogError("Bootstrap server service account failed: {Reason}", result.Reason);
      throw new InvalidOperationException($"Bootstrap server service account failed: {result.Reason}");
    }
  }

  public static async Task EnsureDatabaseCreated(this IHost host)
  {
    await using var scope = host.Services.CreateAsyncScope();
    await using var context = scope.ServiceProvider.GetRequiredService<AppDb>();
    await context.Database.EnsureCreatedAsync();
  }

  /// <summary>
  /// Surfaces OIDC misconfiguration at startup instead of at first sign-in. Warns when the three
  /// OIDC options are only partially set, when the authority is not a usable absolute URI, when a
  /// plain HTTP authority was accepted because OidcRequireHttpsMetadata is false, and when SSO is
  /// configured but public registration is off, so new accounts cannot be created through the
  /// provider on an ongoing basis. Also warns when the configured scopes omit openid, when DisableLocalAuth
  /// refuses local sign-in while no usable OIDC provider is configured, and when DisableLocalAuth together
  /// with DisableFirstUserSelfRegistration leaves an instance with no users and no interactive sign-in path.
  /// </summary>
  public static async Task LogOidcConfigurationWarnings(this IHost host)
  {
    var appOptions = host.Services.GetRequiredService<IOptions<AppOptions>>().Value;
    var logger = host.Services.GetRequiredService<ILogger<Program>>();

    if (appOptions.DisableLocalAuth && !OpenIdConnectRegistration.IsConfigured(appOptions))
    {
      logger.LogWarning(
        "DisableLocalAuth is true but no usable OIDC provider is configured, so local sign-in is refused and no OIDC provider is available. Set DisableLocalAuth to false or complete the OIDC configuration.");
    }

    if (appOptions.DisableLocalAuth && appOptions.DisableFirstUserSelfRegistration)
    {
      await using var scope = host.Services.CreateAsyncScope();
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var hasUsers = await db.Users.AnyAsync();

      var externalRegistrationOpen = appOptions.EnablePublicRegistration &&
        (OpenIdConnectRegistration.IsConfigured(appOptions) ||
          (!string.IsNullOrWhiteSpace(appOptions.GitHubClientId) && !string.IsNullOrWhiteSpace(appOptions.GitHubClientSecret)) ||
          (!string.IsNullOrWhiteSpace(appOptions.MicrosoftClientId) && !string.IsNullOrWhiteSpace(appOptions.MicrosoftClientSecret)));

      if (!hasUsers && !externalRegistrationOpen)
      {
        logger.LogWarning(
          "DisableLocalAuth and DisableFirstUserSelfRegistration are both true and this instance has no users, so no interactive sign-in path remains. Set Bootstrap:AdminEmail and Bootstrap:AdminPassword to create an admin, or enable EnablePublicRegistration with a configured external provider.");
      }
    }

    var hasAuthority = !string.IsNullOrWhiteSpace(appOptions.OidcAuthority);
    var hasClientId = !string.IsNullOrWhiteSpace(appOptions.OidcClientId);
    var hasClientSecret = !string.IsNullOrWhiteSpace(appOptions.OidcClientSecret);
    var setCount = (hasAuthority ? 1 : 0) + (hasClientId ? 1 : 0) + (hasClientSecret ? 1 : 0);

    if (setCount == 0)
    {
      return;
    }

    if (setCount < 3)
    {
      logger.LogWarning(
        "OIDC single sign-on is disabled because the configuration is incomplete. OidcAuthority set: {AuthoritySet}, OidcClientId set: {ClientIdSet}, OidcClientSecret set: {ClientSecretSet}. All three are required.",
        hasAuthority, hasClientId, hasClientSecret);
      return;
    }

    if (!OpenIdConnectRegistration.ResolveScopes(appOptions).Contains("openid", StringComparer.OrdinalIgnoreCase))
    {
      logger.LogWarning(
        "OIDC single sign-on is disabled because the scopes listed in OidcScopes do not include openid. The server sends the list as-is and adds no scopes of its own.");
      return;
    }

    if (!OpenIdConnectRegistration.IsConfigured(appOptions))
    {
      logger.LogWarning(
        "OIDC single sign-on is disabled because OidcAuthority '{Authority}' is not an absolute https URI (or http when OidcRequireHttpsMetadata is false).",
        appOptions.OidcAuthority);
      return;
    }

    if (!appOptions.OidcRequireHttpsMetadata &&
      Uri.TryCreate(appOptions.OidcAuthority, UriKind.Absolute, out var authority) &&
      authority.Scheme == Uri.UriSchemeHttp)
    {
      logger.LogWarning(
        "OIDC single sign-on is using the plain HTTP authority '{Authority}' because OidcRequireHttpsMetadata is false. Sign-in traffic and tokens travel unencrypted.",
        appOptions.OidcAuthority);
    }

    if (!appOptions.EnablePublicRegistration)
    {
      logger.LogWarning(
        "OIDC single sign-on is configured but EnablePublicRegistration is false. New accounts cannot be created through the provider on an ongoing basis. Enable EnablePublicRegistration to allow new SSO users to create accounts.");
    }
  }

  public static async Task SetAllDevicesOffline(this IHost host)
  {
    await using var scope = host.Services.CreateAsyncScope();
    await using var context = scope.ServiceProvider.GetRequiredService<AppDb>();
    await context.Devices.ExecuteUpdateAsync(calls => calls.SetProperty(d => d.IsOnline, false));
  }

  public static async Task SetAllUsersOffline(this IHost host)
  {
    await using var scope = host.Services.CreateAsyncScope();
    await using var context = scope.ServiceProvider.GetRequiredService<AppDb>();
    await context.Users.ExecuteUpdateAsync(calls => calls.SetProperty(d => d.IsOnline, false));
  }
}