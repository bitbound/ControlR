using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Data.Enums;
using ControlR.Web.Server.Services.Users;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

public class ExternalUserCleanupBackgroundServiceTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task CleanExpiredExternalUsers_NeverLoggedIn_AreNotRemoved()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput,
      testDatabaseName: $"{Guid.NewGuid()}",
      extraConfiguration: new Dictionary<string, string?>
      {
        { "AppOptions:ExternalUserCleanupAfterDays", "1" }
      });

    var backgroundService = testApp.Services.GetRequiredService<ExternalUserCleanupBackgroundService>();
    var tenant = await testApp.Services.CreateTestTenant();

    using var setupScope = testApp.CreateScope();
    var userManager = setupScope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

    var neverLoggedIn = new AppUser
    {
      UserName = $"ext-never-{Guid.NewGuid()}",
      Email = $"ext-never-{Guid.NewGuid()}@controlr.local",
      TenantId = tenant.Id,
      AccountType = AccountType.ExternalUser,
      LastLogin = null
    };
    await userManager.CreateAsync(neverLoggedIn);

    testApp.TimeProvider.Advance(TimeSpan.FromDays(30));

    var removedCount = await backgroundService.CleanExpiredExternalUsers(TestContext.Current.CancellationToken);

    Assert.Equal(0, removedCount);

    using var verifyScope = testApp.CreateScope();
    var db = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var exists = await db.Users.AnyAsync(x => x.Id == neverLoggedIn.Id, TestContext.Current.CancellationToken);
    Assert.True(exists);
  }

  [Fact]
  public async Task CleanExpiredExternalUsers_OnlyRemovesExternalAccounts()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput,
      testDatabaseName: $"{Guid.NewGuid()}",
      extraConfiguration: new Dictionary<string, string?>
      {
        { "AppOptions:ExternalUserCleanupAfterDays", "1" }
      });

    var backgroundService = testApp.Services.GetRequiredService<ExternalUserCleanupBackgroundService>();
    var tenant = await testApp.Services.CreateTestTenant();

    using var setupScope = testApp.CreateScope();
    var userManager = setupScope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

    var staleExternal = new AppUser
    {
      UserName = $"ext-{Guid.NewGuid()}",
      Email = $"ext-{Guid.NewGuid()}@controlr.local",
      TenantId = tenant.Id,
      AccountType = AccountType.ExternalUser,
      LastLogin = DateTimeOffset.UtcNow
    };
    await userManager.CreateAsync(staleExternal);

    var regularUser = await testApp.Services.CreateTestUser(tenant.Id);

    testApp.TimeProvider.Advance(TimeSpan.FromDays(2));

    var removedCount = await backgroundService.CleanExpiredExternalUsers(TestContext.Current.CancellationToken);

    Assert.Equal(1, removedCount);

    using var verifyScope = testApp.CreateScope();
    var db = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var regularExists = await db.Users.AnyAsync(x => x.Id == regularUser.Id, TestContext.Current.CancellationToken);
    Assert.True(regularExists);
  }

  [Fact]
  public async Task CleanExpiredExternalUsers_RemovesUsersWithExpiredLastLogin()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput,
      testDatabaseName: $"{Guid.NewGuid()}",
      extraConfiguration: new Dictionary<string, string?>
      {
        { "AppOptions:ExternalUserCleanupAfterDays", "1" }
      });

    var backgroundService = testApp.Services.GetRequiredService<ExternalUserCleanupBackgroundService>();
    var tenant = await testApp.Services.CreateTestTenant();

    using var setupScope = testApp.CreateScope();
    var userManager = setupScope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

    var staleUser = new AppUser
    {
      UserName = $"ext-stale-{Guid.NewGuid()}",
      Email = $"ext-stale-{Guid.NewGuid()}@controlr.local",
      TenantId = tenant.Id,
      AccountType = AccountType.ExternalUser,
      LastLogin = DateTimeOffset.UtcNow
    };
    await userManager.CreateAsync(staleUser);

    testApp.TimeProvider.Advance(TimeSpan.FromDays(2));

    var freshUser = new AppUser
    {
      UserName = $"ext-fresh-{Guid.NewGuid()}",
      Email = $"ext-fresh-{Guid.NewGuid()}@controlr.local",
      TenantId = tenant.Id,
      AccountType = AccountType.ExternalUser,
      LastLogin = testApp.TimeProvider.GetUtcNow()
    };
    await userManager.CreateAsync(freshUser);

    var removedCount = await backgroundService.CleanExpiredExternalUsers(TestContext.Current.CancellationToken);

    Assert.Equal(1, removedCount);

    using var verifyScope = testApp.CreateScope();
    var db = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var staleExists = await db.Users.AnyAsync(x => x.Id == staleUser.Id, TestContext.Current.CancellationToken);
    var freshExists = await db.Users.AnyAsync(x => x.Id == freshUser.Id, TestContext.Current.CancellationToken);

    Assert.False(staleExists);
    Assert.True(freshExists);
  }

  [Fact]
  public async Task CleanExpiredExternalUsers_WhenCleanupDisabled_DoesNothing()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput,
      testDatabaseName: $"{Guid.NewGuid()}",
      extraConfiguration: new Dictionary<string, string?>
      {
        { "AppOptions:ExternalUserCleanupAfterDays", "0" }
      });

    var backgroundService = testApp.Services.GetRequiredService<ExternalUserCleanupBackgroundService>();
    var tenant = await testApp.Services.CreateTestTenant();

    using var setupScope = testApp.CreateScope();
    var userManager = setupScope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

    var externalUser = new AppUser
    {
      UserName = $"ext-{Guid.NewGuid()}",
      Email = $"ext-{Guid.NewGuid()}@controlr.local",
      TenantId = tenant.Id,
      AccountType = AccountType.ExternalUser,
      LastLogin = DateTimeOffset.UtcNow
    };
    await userManager.CreateAsync(externalUser);

    testApp.TimeProvider.Advance(TimeSpan.FromDays(30));

    var removedCount = await backgroundService.CleanExpiredExternalUsers(TestContext.Current.CancellationToken);

    Assert.Equal(0, removedCount);
  }

  [Fact]
  public async Task CleanExpiredExternalUsers_WhenExpiredUserOwnsPersonalLibrary_DeletesIt()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput,
      testDatabaseName: $"{Guid.NewGuid()}",
      useInMemoryDatabase: false,
      extraConfiguration: new Dictionary<string, string?>
      {
        { "AppOptions:ExternalUserCleanupAfterDays", "1" }
      });

    var backgroundService = testApp.Services.GetRequiredService<ExternalUserCleanupBackgroundService>();
    var tenant = await testApp.Services.CreateTestTenant();

    using var setupScope = testApp.CreateScope();
    var userManager = setupScope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

    var externalUser = new AppUser
    {
      UserName = $"ext-{Guid.NewGuid()}",
      Email = $"ext-{Guid.NewGuid()}@controlr.local",
      TenantId = tenant.Id,
      AccountType = AccountType.ExternalUser,
      LastLogin = DateTimeOffset.UtcNow
    };
    await userManager.CreateAsync(externalUser);

    await using var db = setupScope.ServiceProvider.GetRequiredService<AppDb>();
    db.ScriptFolders.Add(new ScriptFolder
    {
      TenantId = tenant.Id,
      Name = "Mine",
      OwnerUserId = externalUser.Id
    });
    db.ScriptDefinitions.Add(new ScriptDefinition
    {
      TenantId = tenant.Id,
      Name = "Mine.ps1",
      Content = "Write-Output 'mine'",
      OwnerUserId = externalUser.Id
    });
    var tenantFolder = new ScriptFolder { TenantId = tenant.Id, Name = "Shared", OwnerUserId = null };
    var tenantScript = new ScriptDefinition
    {
      TenantId = tenant.Id,
      Name = "Shared.ps1",
      Content = "Write-Output 'shared'",
      OwnerUserId = null
    };
    db.ScriptFolders.Add(tenantFolder);
    db.ScriptDefinitions.Add(tenantScript);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    testApp.TimeProvider.Advance(TimeSpan.FromDays(30));

    var removedCount = await backgroundService.CleanExpiredExternalUsers(TestContext.Current.CancellationToken);

    Assert.Equal(1, removedCount);

    // The bulk delete bypasses EF's client-side cascades, so the database foreign keys have to
    // remove the personal library instead of promoting it into the tenant library. The counts pin
    // deletion rather than promotion, and the shared tenant library is untouched, which is the
    // failure mode that matters for an unattended job.
    using var verifyScope = testApp.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    Assert.Equal(1, await verifyDb.ScriptFolders.CountAsync(x => x.TenantId == tenant.Id, TestContext.Current.CancellationToken));
    Assert.Equal(1, await verifyDb.ScriptDefinitions.CountAsync(x => x.TenantId == tenant.Id, TestContext.Current.CancellationToken));
    Assert.True(await verifyDb.ScriptFolders.AnyAsync(x => x.Id == tenantFolder.Id, TestContext.Current.CancellationToken));
    Assert.True(await verifyDb.ScriptDefinitions.AnyAsync(x => x.Id == tenantScript.Id, TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CleanExpiredExternalUsers_WhenExpiredUserWasInvited_RemovesTheirInviteRows()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput,
      testDatabaseName: $"{Guid.NewGuid()}",
      useInMemoryDatabase: false,
      extraConfiguration: new Dictionary<string, string?>
      {
        { "AppOptions:ExternalUserCleanupAfterDays", "1" }
      });

    var backgroundService = testApp.Services.GetRequiredService<ExternalUserCleanupBackgroundService>();
    var tenant = await testApp.Services.CreateTestTenant();

    using var setupScope = testApp.CreateScope();
    var userManager = setupScope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

    var email = $"Ext-{Guid.NewGuid():N}@Controlr.Local";
    var externalUser = new AppUser
    {
      UserName = $"ext-{Guid.NewGuid()}",
      Email = email,
      TenantId = tenant.Id,
      AccountType = AccountType.ExternalUser,
      LastLogin = DateTimeOffset.UtcNow
    };
    await userManager.CreateAsync(externalUser);

    await using var db = setupScope.ServiceProvider.GetRequiredService<AppDb>();
    db.TenantInvites.Add(new TenantInvite
    {
      ActivationCode = $"expired-invite-{Guid.NewGuid()}",
      InviteeEmail = email.ToLowerInvariant(),
      TenantId = tenant.Id
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    testApp.TimeProvider.Advance(TimeSpan.FromDays(30));

    var removedCount = await backgroundService.CleanExpiredExternalUsers(TestContext.Current.CancellationToken);

    Assert.Equal(1, removedCount);

    // Ignoring the tenant filter, because the row is matched by email alone, the same way the
    // account claim path looks one up.
    using var verifyScope = testApp.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    Assert.Equal(
      0,
      await verifyDb.TenantInvites.IgnoreQueryFilters().CountAsync(
        x => x.InviteeEmail == email.ToLowerInvariant(), TestContext.Current.CancellationToken));
  }
}
