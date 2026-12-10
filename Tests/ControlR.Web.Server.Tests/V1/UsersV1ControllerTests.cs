using ControlR.Web.Server.Api.V1;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services;
using ControlR.Web.Server.Services.Authorization;
using ControlR.Web.Server.Services.Users;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.PersonalAccessTokens;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Users;

namespace ControlR.Web.Server.Tests.V1;

/// <summary>
/// User CRUD and the per-user PAT sub-resource on the V1 controller: required-tenantId
/// resolution, cross-tenant invisibility, the preset authority gates carried over from the
/// internal endpoint, and the temporary-password reset contract.
/// </summary>
public class UsersV1ControllerTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task AdminResetPassword_ReturnsTemporaryPassword_AndRequiresPasswordChange()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-reset@test.local",
      presets: PermissionPresets.TenantAdministrator);
    var targetUser = await services.CreateTestUser(tenant.Id, "v1-reset-target@t.local");

    var result = await controller.AdminResetPassword(
      services.GetRequiredService<IPasswordManager>(),
      targetUser.Id,
      tenant.Id);

    var okResult = Assert.IsType<OkObjectResult>(result.Result);
    var dto = Assert.IsType<AdminResetPasswordResponseDto>(okResult.Value);

    var identityOptions = services.GetRequiredService<IOptions<IdentityOptions>>();
    Assert.Equal(identityOptions.Value.Password.RequiredLength, dto.TemporaryPassword.Length);

    using var verificationScope = testApp.CreateScope();
    var verificationUserManager = verificationScope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
    var refreshedUser = await verificationUserManager.FindByIdAsync(targetUser.Id.ToString());
    Assert.NotNull(refreshedUser);
    Assert.True(refreshedUser.RequirePasswordChange);
    Assert.True(await verificationUserManager.CheckPasswordAsync(refreshedUser, dto.TemporaryPassword));
  }

  [Fact]
  public async Task AdminResetPassword_WhenTargetInOtherTenant_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenantA, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-reset-bad@test.local",
      presets: PermissionPresets.TenantAdministrator);

    // Address the caller's own tenant so the tenant check passes and the manager's own
    // cross-tenant "User not found." refusal is what the test observes.
    var foreignTenant = await services.CreateTestTenant("V1 Reset Foreign");
    var foreignUser = await services.CreateTestUser(foreignTenant.Id, "v1-foreign@t.local");

    var result = await controller.AdminResetPassword(
      services.GetRequiredService<IPasswordManager>(),
      foreignUser.Id,
      tenantA.Id);

    Assert.IsType<NotFoundResult>(result.Result);
  }

  [Fact]
  public async Task CreateUserPersonalAccessToken_ForwardsExpiryToPersistedToken()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-pat-expiry@test.local",
      presets: PermissionPresets.TenantAdministrator);
    var targetUser = await services.CreateTestUser(tenant.Id, "v1-pat-expiry-target@t.local");
    var manager = services.GetRequiredService<IPersonalAccessTokenManager>();

    var expiresAt = DateTimeOffset.UtcNow.AddDays(30);

    var createResult = await controller.CreateUserPersonalAccessToken(
      manager,
      services.GetRequiredService<AppDb>(),
      targetUser.Id,
      tenant.Id,
      new CreatePersonalAccessTokenRequestDto(
        "Expiring Admin PAT",
        PersonalAccessTokenPermissionMode.InheritOwner,
        ExpiresAt: expiresAt),
      TestContext.Current.CancellationToken);

    var created = Assert.IsType<CreatedAtActionResult>(createResult.Result);
    var createDto = Assert.IsType<CreatePersonalAccessTokenResponseDto>(created.Value);
    Assert.Equal(expiresAt, createDto.PersonalAccessToken.ExpiresAt);

    // The write path must persist the expiry, not just echo it in the response.
    var persisted = Assert.Single(await manager.GetForUser(targetUser.Id));
    Assert.Equal(expiresAt, persisted.ExpiresAt);
  }

  [Fact]
  public async Task CreateUserPersonalAccessToken_WhenTargetIsOutsideTenant_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenantA, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-pat-other@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var otherTenant = await services.CreateTestTenant("V1 PAT Other");
    var otherUser = await services.CreateTestUser(otherTenant.Id, "v1-pat-other-user@t.local");

    var result = await controller.CreateUserPersonalAccessToken(
      services.GetRequiredService<IPersonalAccessTokenManager>(),
      services.GetRequiredService<AppDb>(),
      otherUser.Id,
      tenantA.Id,
      new CreatePersonalAccessTokenRequestDto("Should Fail", PersonalAccessTokenPermissionMode.InheritOwner),
      TestContext.Current.CancellationToken);

    Assert.IsType<NotFoundResult>(result.Result);
  }

  [Theory]
  [InlineData(PermissionPresets.TenantAdministrator)]
  [InlineData(PermissionPresets.DeviceSuperUser)]
  public async Task Create_WhenCallerHasOnlyTenantUsersWrite_ForbidsPreset(string presetName)
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-create-userswrite@test.local",
      presets: []);

    await using var db = services.GetRequiredService<AppDb>();
    db.PermissionAssignments.Add(PermissionAssignment.CreateGrant(
      PermissionPrincipalKind.User,
      caller.Id,
      PermissionNames.TenantUsersWrite,
      PermissionScopeKind.Tenant,
      tenant.Id,
      tenant.Id,
      new PrincipalDescriptor(PrincipalType.User, caller.Id, tenant.Id)));
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = await controller.Create(
      services.GetRequiredService<AppDb>(),
      services.GetRequiredService<IPermissionEvaluator>(),
      services.GetRequiredService<IUserCreator>(),
      tenant.Id,
      new CreateUserRequestDto("escalation", "v1-escalation@t.local", "P@ssw0rd!", [presetName]),
      TestContext.Current.CancellationToken);

    Assert.IsType<ForbidResult>(result.Result);

    var createdUser = await db.Users.FirstOrDefaultAsync(
      u => u.Email == "v1-escalation@t.local", TestContext.Current.CancellationToken);
    Assert.Null(createdUser);
  }

  [Fact]
  public async Task Create_WhenCallerLacksTenantPermissionsDeny_ForbidsTenantAdministratorPreset()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-create-nodeny@test.local",
      presets: []);

    // TenantPermissionsWrite alone must not mint a tenant administrator. The preset also
    // requires the deny authority, so this caller is refused even though it can write grants.
    await using var db = services.GetRequiredService<AppDb>();
    db.PermissionAssignments.AddRange(
      PermissionAssignment.CreateGrant(
        PermissionPrincipalKind.User,
        caller.Id,
        PermissionNames.TenantUsersWrite,
        PermissionScopeKind.Tenant,
        tenant.Id,
        tenant.Id,
        new PrincipalDescriptor(PrincipalType.User, caller.Id, tenant.Id)),
      PermissionAssignment.CreateGrant(
        PermissionPrincipalKind.User,
        caller.Id,
        PermissionNames.TenantPermissionsWrite,
        PermissionScopeKind.Tenant,
        tenant.Id,
        tenant.Id,
        new PrincipalDescriptor(PrincipalType.User, caller.Id, tenant.Id)));
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = await controller.Create(
      services.GetRequiredService<AppDb>(),
      services.GetRequiredService<IPermissionEvaluator>(),
      services.GetRequiredService<IUserCreator>(),
      tenant.Id,
      new CreateUserRequestDto("escalation", "v1-escalation@t.local", "P@ssw0rd!", [PermissionPresets.TenantAdministrator]),
      TestContext.Current.CancellationToken);

    Assert.IsType<ForbidResult>(result.Result);

    var createdUser = await db.Users.FirstOrDefaultAsync(
      u => u.Email == "v1-escalation@t.local", TestContext.Current.CancellationToken);
    Assert.Null(createdUser);
  }

  [Fact]
  public async Task Create_WhenCallerRequestsAnotherTenant_Forbids()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, _, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-create-forbid@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var foreignTenant = await services.CreateTestTenant("V1 Create Foreign");

    var result = await controller.Create(
      services.GetRequiredService<AppDb>(),
      services.GetRequiredService<IPermissionEvaluator>(),
      services.GetRequiredService<IUserCreator>(),
      foreignTenant.Id,
      new CreateUserRequestDto("stray", "stray@t.local", "P@ssw0rd!", null),
      TestContext.Current.CancellationToken);

    Assert.IsType<ForbidResult>(result.Result);
  }

  [Fact]
  public async Task Create_WhenPresetIsUnknown_ReturnsBadRequest()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-create-badpreset@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var result = await controller.Create(
      services.GetRequiredService<AppDb>(),
      services.GetRequiredService<IPermissionEvaluator>(),
      services.GetRequiredService<IUserCreator>(),
      tenant.Id,
      new CreateUserRequestDto("nouser", "nouser@t.local", "P@ssw0rd!", ["Nonexistent Preset"]),
      TestContext.Current.CancellationToken);

    ProblemDetailsAsserts.AssertProblem(
      result.Result,
      StatusCodes.Status400BadRequest,
      "Invalid request.",
      "Presets not found: Nonexistent Preset");
  }

  [Fact]
  public async Task Create_WhenTenantAdminRequestsServerAdministratorPreset_Forbids()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-create-serveradmin@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var result = await controller.Create(
      services.GetRequiredService<AppDb>(),
      services.GetRequiredService<IPermissionEvaluator>(),
      services.GetRequiredService<IUserCreator>(),
      tenant.Id,
      new CreateUserRequestDto("escalation", "v1-escalation@t.local", "P@ssw0rd!", [PermissionPresets.ServerAdministrator]),
      TestContext.Current.CancellationToken);

    Assert.IsType<ForbidResult>(result.Result);

    await using var db = services.GetRequiredService<AppDb>();
    var createdUser = await db.Users.FirstOrDefaultAsync(
      u => u.Email == "v1-escalation@t.local", TestContext.Current.CancellationToken);
    Assert.Null(createdUser);
  }

  [Fact]
  public async Task Create_WithPresets_GrantsSeededPermissions_AndReturnsCreated()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-create@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var result = await controller.Create(
      services.GetRequiredService<AppDb>(),
      services.GetRequiredService<IPermissionEvaluator>(),
      services.GetRequiredService<IUserCreator>(),
      tenant.Id,
      new CreateUserRequestDto("newuser", "newuser@t.local", "P@ssw0rd!", [PermissionPresets.DeviceSuperUser]),
      TestContext.Current.CancellationToken);

    var created = Assert.IsType<CreatedAtActionResult>(result.Result);
    var dto = Assert.IsType<UserResponseDto>(created.Value);
    Assert.Equal("newuser@t.local", dto.Email);

    await using var db = services.GetRequiredService<AppDb>();
    var hasDeviceRead = await db.PermissionAssignments.AnyAsync(
      x => x.PrincipalId == dto.Id && x.PermissionName == PermissionNames.DeviceRead,
      TestContext.Current.CancellationToken);
    Assert.True(hasDeviceRead);
  }

  [Fact]
  public async Task DeleteUserPersonalAccessToken_WhenTargetIsOutsideTenant_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenantA, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-pat-delete-other@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var otherTenant = await services.CreateTestTenant("V1 PAT Delete Other");
    var otherUser = await services.CreateTestUser(otherTenant.Id, "v1-pat-delete-other-user@t.local");
    var manager = services.GetRequiredService<IPersonalAccessTokenManager>();
    var token = await manager.CreateToken(
      new InternalDtos.CreatePersonalAccessTokenRequestDto("Foreign PAT", PersonalAccessTokenPermissionMode.InheritOwner),
      otherUser.Id,
      new PrincipalDescriptor(PrincipalType.User, otherUser.Id, otherTenant.Id));
    Assert.True(token.IsSuccess);

    var result = await controller.DeleteUserPersonalAccessToken(
      manager,
      services.GetRequiredService<AppDb>(),
      otherUser.Id,
      token.Value.PersonalAccessToken.Id,
      tenantA.Id,
      TestContext.Current.CancellationToken);

    Assert.IsType<NotFoundResult>(result);
  }

  [Fact]
  public async Task Delete_WhenCallerIsSelf_ReturnsBadRequest()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, user) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-selfdelete@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var result = await controller.Delete(
      services.GetRequiredService<UserManager<AppUser>>(),
      services.GetRequiredService<AppDb>(),
      user.Id,
      tenant.Id,
      TestContext.Current.CancellationToken);

    ProblemDetailsAsserts.AssertProblem(
      result,
      StatusCodes.Status400BadRequest,
      "Invalid request.",
      "You cannot delete your own account. Use the identity-management pages instead.");
  }

  [Fact]
  public async Task Delete_WhenPersonalScriptHasSchedule_RemovesScheduleTargetsAndRuns()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-delete-schedule@test.local",
      presets: PermissionPresets.TenantAdministrator);
    var targetUser = await services.CreateTestUser(tenant.Id, "v1-delete-scheduled@t.local");
    var device = await services.CreateTestDevice(tenant.Id);
    var tenantDevice = await services.CreateTestDevice(tenant.Id);

    // Seed in its own scope so the delete context tracks only the user and the database
    // cascade does the deleting, as it does in production.
    using var seedScope = testApp.CreateScope();
    await using var seedDb = seedScope.ServiceProvider.GetRequiredService<AppDb>();
    var script = new ScriptDefinition
    {
      TenantId = tenant.Id,
      Name = "Personal.ps1",
      Content = "Write-Output 'personal'",
      OwnerUserId = targetUser.Id
    };
    var personalRun = new ScriptRun
    {
      TenantId = tenant.Id,
      StartedAt = DateTimeOffset.UtcNow,
      Results =
      [
        new ScriptRunResult
        {
          TenantId = tenant.Id,
          DeviceId = device.Id,
          Status = ScriptRunResultStatus.Succeeded
        }
      ]
    };
    var schedule = new ScriptSchedule
    {
      TenantId = tenant.Id,
      Name = "Personal schedule",
      Script = script,
      CreatedById = targetUser.Id,
      StartAt = new DateTime(2026, 1, 1, 0, 17, 0),
      TimeZoneId = "UTC",
      Targets =
      [
        new ScriptScheduleTarget
        {
          TenantId = tenant.Id,
          Kind = ScriptScheduleTargetKind.Device,
          DeviceId = device.Id
        }
      ],
      Runs = [personalRun]
    };
    var tenantScript = new ScriptDefinition
    {
      TenantId = tenant.Id,
      Name = "Tenant.ps1",
      Content = "Write-Output 'tenant'",
      OwnerUserId = null
    };
    var tenantRun = new ScriptRun
    {
      TenantId = tenant.Id,
      StartedAt = DateTimeOffset.UtcNow,
      Results =
      [
        new ScriptRunResult
        {
          TenantId = tenant.Id,
          DeviceId = tenantDevice.Id,
          Status = ScriptRunResultStatus.Succeeded
        }
      ]
    };
    var tenantSchedule = new ScriptSchedule
    {
      TenantId = tenant.Id,
      Name = "Tenant schedule",
      Script = tenantScript,
      CreatedById = caller.Id,
      StartAt = new DateTime(2026, 1, 1, 0, 17, 0),
      TimeZoneId = "UTC",
      Targets =
      [
        new ScriptScheduleTarget
        {
          TenantId = tenant.Id,
          Kind = ScriptScheduleTargetKind.Device,
          DeviceId = tenantDevice.Id
        }
      ],
      Runs = [tenantRun]
    };
    seedDb.ScriptSchedules.AddRange(schedule, tenantSchedule);
    await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);

    await using var db = services.GetRequiredService<AppDb>();
    var result = await controller.Delete(
      services.GetRequiredService<UserManager<AppUser>>(),
      db,
      targetUser.Id,
      tenant.Id,
      TestContext.Current.CancellationToken);

    Assert.IsType<NoContentResult>(result);

    // A schedule cannot outlive its script, so the user delete takes the personal chain with it.
    // The tenant library's own schedule chain is a separate graph and survives, which proves the
    // cascade follows the deleted user's script rather than sweeping the tenant.
    Assert.False(await db.ScriptDefinitions.AnyAsync(x => x.Id == script.Id, TestContext.Current.CancellationToken));
    Assert.False(await db.ScriptSchedules.AnyAsync(x => x.Id == schedule.Id, TestContext.Current.CancellationToken));
    Assert.False(await db.ScriptScheduleTargets.AnyAsync(x => x.ScheduleId == schedule.Id, TestContext.Current.CancellationToken));
    Assert.False(await db.ScriptRuns.AnyAsync(x => x.Id == personalRun.Id, TestContext.Current.CancellationToken));
    Assert.False(await db.ScriptRunResults.AnyAsync(x => x.RunId == personalRun.Id, TestContext.Current.CancellationToken));
    Assert.True(await db.ScriptDefinitions.AnyAsync(x => x.Id == tenantScript.Id, TestContext.Current.CancellationToken));
    Assert.True(await db.ScriptSchedules.AnyAsync(x => x.Id == tenantSchedule.Id, TestContext.Current.CancellationToken));
    Assert.True(await db.ScriptRuns.AnyAsync(x => x.Id == tenantRun.Id, TestContext.Current.CancellationToken));
    Assert.True(await db.ScriptRunResults.AnyAsync(x => x.RunId == tenantRun.Id, TestContext.Current.CancellationToken));
    Assert.True(await db.Devices.AnyAsync(x => x.Id == device.Id, TestContext.Current.CancellationToken));
    Assert.True(await db.Devices.AnyAsync(x => x.Id == tenantDevice.Id, TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task Delete_WhenTargetHasPendingInvite_RemovesInviteRow()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-delete-invite@test.local",
      presets: PermissionPresets.TenantAdministrator);
    var targetUser = await services.CreateTestUser(tenant.Id, "V1-Delete-Invitee@T.Local");

    // The account claim path matches an invite by email alone, so the row has to be present before
    // the delete for the phantom-invite path to be reachable at all.
    using var seedScope = testApp.CreateScope();
    await using var seedDb = seedScope.ServiceProvider.GetRequiredService<AppDb>();
    seedDb.TenantInvites.Add(new TenantInvite
    {
      ActivationCode = "v1-delete-invite-activation",
      InviteeEmail = "v1-delete-invitee@t.local",
      TenantId = tenant.Id,
    });
    await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = await controller.Delete(
      services.GetRequiredService<UserManager<AppUser>>(),
      services.GetRequiredService<AppDb>(),
      targetUser.Id,
      tenant.Id,
      TestContext.Current.CancellationToken);

    Assert.IsType<NoContentResult>(result);

    using var checkScope = testApp.CreateScope();
    var checkDb = checkScope.ServiceProvider.GetRequiredService<AppDb>();
    Assert.Equal(
      0,
      await checkDb.TenantInvites.CountAsync(
        x => x.InviteeEmail == "v1-delete-invitee@t.local", TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task Delete_WhenTargetInOtherTenant_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenantA, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-delete-a@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var foreignTenant = await services.CreateTestTenant("V1 Delete Foreign");
    var foreignUser = await services.CreateTestUser(foreignTenant.Id, "v1-delete-foreign@t.local");

    var result = await controller.Delete(
      services.GetRequiredService<UserManager<AppUser>>(),
      services.GetRequiredService<AppDb>(),
      foreignUser.Id,
      tenantA.Id,
      TestContext.Current.CancellationToken);

    Assert.IsType<NotFoundResult>(result);
  }

  [Fact]
  public async Task Delete_WhenTargetIsValid_RemovesUser()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-delete@test.local",
      presets: PermissionPresets.TenantAdministrator);
    var targetUser = await services.CreateTestUser(tenant.Id, "v1-delete-target@t.local");

    var result = await controller.Delete(
      services.GetRequiredService<UserManager<AppUser>>(),
      services.GetRequiredService<AppDb>(),
      targetUser.Id,
      tenant.Id,
      TestContext.Current.CancellationToken);

    Assert.IsType<NoContentResult>(result);

    await using var appDb = services.GetRequiredService<AppDb>();
    var remaining = await appDb.Users.CountAsync(
      x => x.Id == targetUser.Id, TestContext.Current.CancellationToken);
    Assert.Equal(0, remaining);
  }

  [Fact]
  public async Task Delete_WhenUserOwnsPersonalLibrary_DeletesItAndKeepsTenantLibrary()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-delete-owner@test.local",
      presets: PermissionPresets.TenantAdministrator);
    var targetUser = await services.CreateTestUser(tenant.Id, "v1-delete-library@t.local");
    var otherUser = await services.CreateTestUser(tenant.Id, "v1-delete-other@t.local");

    // Seed in its own scope so the delete context tracks only the user and the database
    // cascade does the deleting, as it does in production.
    using var seedScope = testApp.CreateScope();
    await using var seedDb = seedScope.ServiceProvider.GetRequiredService<AppDb>();
    var tenantFolder = new ScriptFolder { TenantId = tenant.Id, Name = "Shared", OwnerUserId = null };
    var otherFolder = new ScriptFolder { TenantId = tenant.Id, Name = "Theirs", OwnerUserId = otherUser.Id };
    var personalRoot = new ScriptFolder { TenantId = tenant.Id, Name = "Mine", OwnerUserId = targetUser.Id };
    var personalChild = new ScriptFolder
    {
      TenantId = tenant.Id,
      Name = "Nested",
      OwnerUserId = targetUser.Id,
      Parent = personalRoot
    };
    seedDb.ScriptFolders.AddRange(tenantFolder, otherFolder, personalRoot, personalChild);
    seedDb.ScriptDefinitions.AddRange(
      new ScriptDefinition
      {
        TenantId = tenant.Id,
        Name = "Shared.ps1",
        Content = "Write-Output 'shared'",
        Folder = tenantFolder
      },
      new ScriptDefinition
      {
        TenantId = tenant.Id,
        Name = "Nested.ps1",
        Content = "Write-Output 'nested'",
        Folder = personalChild,
        OwnerUserId = targetUser.Id
      },
      new ScriptDefinition
      {
        TenantId = tenant.Id,
        Name = "Root.ps1",
        Content = "Write-Output 'root'",
        OwnerUserId = targetUser.Id
      },
      new ScriptDefinition
      {
        TenantId = tenant.Id,
        Name = "Theirs.ps1",
        Content = "Write-Output 'theirs'",
        Folder = otherFolder,
        OwnerUserId = otherUser.Id
      });
    await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);

    await using var db = services.GetRequiredService<AppDb>();
    var result = await controller.Delete(
      services.GetRequiredService<UserManager<AppUser>>(),
      db,
      targetUser.Id,
      tenant.Id,
      TestContext.Current.CancellationToken);

    Assert.IsType<NoContentResult>(result);

    // The personal library goes with its owner, and the cascade is owner-scoped. The counts pin
    // deletion rather than promotion: SetNull would leave the personal rows behind with a null
    // owner and inflate these. The tenant library and another user's personal library are untouched.
    Assert.Equal(2, await db.ScriptFolders.CountAsync(x => x.TenantId == tenant.Id, TestContext.Current.CancellationToken));
    Assert.Equal(2, await db.ScriptDefinitions.CountAsync(x => x.TenantId == tenant.Id, TestContext.Current.CancellationToken));
    Assert.True(await db.ScriptFolders.AnyAsync(x => x.Id == tenantFolder.Id, TestContext.Current.CancellationToken));
    Assert.True(await db.ScriptFolders.AnyAsync(x => x.Id == otherFolder.Id, TestContext.Current.CancellationToken));
    Assert.True(await db.ScriptDefinitions.AnyAsync(x => x.Name == "Shared.ps1", TestContext.Current.CancellationToken));
    Assert.True(await db.ScriptDefinitions.AnyAsync(x => x.Name == "Theirs.ps1", TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task GetAll_ExcludesOtherTenantsUsers()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenantA, caller) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-all-a@test.local",
      presets: PermissionPresets.TenantAdministrator);

    await services.CreateTestUser(tenantA.Id, "v1-all-mine@t.local");
    var tenantB = await services.CreateTestTenant("V1 All B");
    var foreignUser = await services.CreateTestUser(tenantB.Id, "v1-all-theirs@t.local");

    var result = await controller.GetAll(
      services.GetRequiredService<AppDb>(),
      tenantA.Id,
      TestContext.Current.CancellationToken);

    var ok = Assert.IsType<OkObjectResult>(result.Result);
    var response = Assert.IsType<UsersResponseDto>(ok.Value);

    Assert.Contains(response.Items, x => x.Id == caller.Id);
    Assert.DoesNotContain(response.Items, x => x.Id == foreignUser.Id);
  }

  [Fact]
  public async Task GetUserPersonalAccessTokens_WhenTargetIsOutsideTenant_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenantA, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-pat-get-other@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var otherTenant = await services.CreateTestTenant("V1 PAT Get Other");
    var otherUser = await services.CreateTestUser(otherTenant.Id, "v1-pat-get-other-user@t.local");
    var manager = services.GetRequiredService<IPersonalAccessTokenManager>();
    var token = await manager.CreateToken(
      new InternalDtos.CreatePersonalAccessTokenRequestDto("Foreign PAT", PersonalAccessTokenPermissionMode.InheritOwner),
      otherUser.Id,
      new PrincipalDescriptor(PrincipalType.User, otherUser.Id, otherTenant.Id));
    Assert.True(token.IsSuccess);

    var result = await controller.GetUserPersonalAccessTokens(
      manager,
      services.GetRequiredService<AppDb>(),
      otherUser.Id,
      tenantA.Id,
      TestContext.Current.CancellationToken);

    Assert.IsType<NotFoundResult>(result.Result);
  }

  [Fact]
  public async Task PersonalAccessTokenCrud_ManagesTokens_ForTargetUserInTenant()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-pat-crud@test.local",
      presets: PermissionPresets.TenantAdministrator);
    var targetUser = await services.CreateTestUser(tenant.Id, "v1-pat-target@t.local");

    var createResult = await controller.CreateUserPersonalAccessToken(
      services.GetRequiredService<IPersonalAccessTokenManager>(),
      services.GetRequiredService<AppDb>(),
      targetUser.Id,
      tenant.Id,
      new CreatePersonalAccessTokenRequestDto("Admin Created PAT", PersonalAccessTokenPermissionMode.InheritOwner),
      TestContext.Current.CancellationToken);

    var created = Assert.IsType<CreatedAtActionResult>(createResult.Result);
    var createDto = Assert.IsType<CreatePersonalAccessTokenResponseDto>(created.Value);
    Assert.False(string.IsNullOrWhiteSpace(createDto.PlainTextToken));

    var getResult = await controller.GetUserPersonalAccessTokens(
      services.GetRequiredService<IPersonalAccessTokenManager>(),
      services.GetRequiredService<AppDb>(),
      targetUser.Id,
      tenant.Id,
      TestContext.Current.CancellationToken);

    var getOk = Assert.IsType<OkObjectResult>(getResult.Result);
    var tokens = Assert.IsType<PersonalAccessTokensResponseDto>(getOk.Value).Items;
    var createdToken = Assert.Single(tokens);
    Assert.Equal(createDto.PersonalAccessToken.Id, createdToken.Id);

    var updateResult = await controller.UpdateUserPersonalAccessToken(
      services.GetRequiredService<IPersonalAccessTokenManager>(),
      services.GetRequiredService<AppDb>(),
      targetUser.Id,
      createdToken.Id,
      tenant.Id,
      new UpdatePersonalAccessTokenRequestDto("Renamed PAT"),
      TestContext.Current.CancellationToken);

    var updateOk = Assert.IsType<OkObjectResult>(updateResult.Result);
    var updatedToken = Assert.IsType<PersonalAccessTokenResponseDto>(updateOk.Value);
    Assert.Equal("Renamed PAT", updatedToken.Name);

    var deleteResult = await controller.DeleteUserPersonalAccessToken(
      services.GetRequiredService<IPersonalAccessTokenManager>(),
      services.GetRequiredService<AppDb>(),
      targetUser.Id,
      createdToken.Id,
      tenant.Id,
      TestContext.Current.CancellationToken);

    Assert.IsType<NoContentResult>(deleteResult);

    var finalGetResult = await controller.GetUserPersonalAccessTokens(
      services.GetRequiredService<IPersonalAccessTokenManager>(),
      services.GetRequiredService<AppDb>(),
      targetUser.Id,
      tenant.Id,
      TestContext.Current.CancellationToken);

    var finalGetOk = Assert.IsType<OkObjectResult>(finalGetResult.Result);
    var finalTokens = Assert.IsType<PersonalAccessTokensResponseDto>(finalGetOk.Value).Items;
    Assert.Empty(finalTokens);
  }

  [Fact]
  public async Task UpdateUserPersonalAccessToken_WhenTargetIsOutsideTenant_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenantA, _) = await scope.CreateControllerWithTestData<UsersController>(
      userEmail: "v1-pat-update-other@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var otherTenant = await services.CreateTestTenant("V1 PAT Update Other");
    var otherUser = await services.CreateTestUser(otherTenant.Id, "v1-pat-update-other-user@t.local");
    var manager = services.GetRequiredService<IPersonalAccessTokenManager>();
    var token = await manager.CreateToken(
      new InternalDtos.CreatePersonalAccessTokenRequestDto("Foreign PAT", PersonalAccessTokenPermissionMode.InheritOwner),
      otherUser.Id,
      new PrincipalDescriptor(PrincipalType.User, otherUser.Id, otherTenant.Id));
    Assert.True(token.IsSuccess);

    var result = await controller.UpdateUserPersonalAccessToken(
      manager,
      services.GetRequiredService<AppDb>(),
      otherUser.Id,
      token.Value.PersonalAccessToken.Id,
      tenantA.Id,
      new UpdatePersonalAccessTokenRequestDto("Renamed Foreign PAT"),
      TestContext.Current.CancellationToken);

    Assert.IsType<NotFoundResult>(result.Result);
  }
}
