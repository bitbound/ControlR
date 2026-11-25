using ControlR.Web.Server.Api.V1;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services;
using ControlR.Web.Server.Services.Authorization;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Invites;

namespace ControlR.Web.Server.Tests.V1;

/// <summary>
/// Tenant invitation CRUD on the V1 controller: required-tenantId resolution, 201/204
/// conventions, the Items envelope, tenant isolation, and the TenantUsersWrite gate that
/// controls whether the returned invite URL carries the activation code.
/// </summary>
public class InvitesV1ControllerTests(ITestOutputHelper testOutput)
{
  private const string InviteConfirmationBasePath = "/invite-confirmation";
  private const string PublicBaseUrl = "https://invites.test";

  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task AcceptInvite_WhenSsoEnabled_RefusesPendingInvite()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(
      _testOutput,
      extraConfiguration: new Dictionary<string, string?>
      {
        ["AppOptions:PublicBaseUrl"] = PublicBaseUrl,
        ["Oidc:Authority"] = "https://idp.test/realms/controlr",
        ["Oidc:ClientId"] = "controlr-client",
        ["Oidc:ClientSecret"] = "secret",
      });
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var tenant = await services.CreateTestTenant("Invites SSO Accept");
    await services.CreateTestUser(tenant.Id, "pre-sso-invitee@test.local");

    // The invite predates the SSO setting, so seed the row directly instead of creating it
    // through the now-refused create path.
    var dbFactory = services.GetRequiredService<IDbContextFactory<AppDb>>();
    await using var db = await dbFactory.CreateDbContextAsync(TestContext.Current.CancellationToken);
    db.TenantInvites.Add(new TenantInvite
    {
      ActivationCode = "pre-sso-activation-code",
      InviteeEmail = "pre-sso-invitee@test.local",
      TenantId = tenant.Id,
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var provider = services.GetRequiredService<ITenantInvitesProvider>();
    var result = await provider.AcceptInvite(new InternalDtos.AcceptInvitationRequestDto(
      "pre-sso-activation-code",
      "pre-sso-invitee@test.local",
      "NewPassword1!"));

    Assert.False(result.IsSuccess);
    Assert.Contains("single sign-on", result.Reason);
  }

  [Fact]
  public async Task CreateInvite_WhenSsoEnabled_RefusesOnServer()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(
      _testOutput,
      extraConfiguration: new Dictionary<string, string?>
      {
        ["AppOptions:PublicBaseUrl"] = PublicBaseUrl,
        ["Oidc:Authority"] = "https://idp.test/realms/controlr",
        ["Oidc:ClientId"] = "controlr-client",
        ["Oidc:ClientSecret"] = "secret",
      });
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var tenant = await services.CreateTestTenant("Invites SSO");

    var provider = services.GetRequiredService<ITenantInvitesProvider>();
    var result = await provider.CreateInvite("sso-invitee@test.local", tenant.Id, TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Contains("single sign-on", result.Reason);
  }

  [Fact]
  public async Task Create_ReturnsCreatedWithActivationCodeUrl()
  {
    await using var testApp = await CreateApp();
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InvitesController>(
      userEmail: "invites-create@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var result = await controller.Create(
      services.GetRequiredService<ITenantInvitesProvider>(),
      tenant.Id,
      new CreateInviteRequestDto("invitee@test.local"));

    var created = Assert.IsType<CreatedAtActionResult>(result.Result);
    var dto = Assert.IsType<InviteResponseDto>(created.Value);
    Assert.Equal("invitee@test.local", dto.InviteeEmail);
    Assert.StartsWith($"{InviteConfirmationBasePath}/", dto.InviteUrl.AbsolutePath);
    Assert.StartsWith(PublicBaseUrl, dto.InviteUrl.ToString());
  }

  [Fact]
  public async Task Create_WhenCallerRequestsAnotherTenant_Forbids()
  {
    await using var testApp = await CreateApp();
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, _, _) = await scope.CreateControllerWithTestData<InvitesController>(
      userEmail: "invites-forbid@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var foreignTenant = await services.CreateTestTenant("Invites Foreign");

    var result = await controller.Create(
      services.GetRequiredService<ITenantInvitesProvider>(),
      foreignTenant.Id,
      new CreateInviteRequestDto("stray@test.local"));

    Assert.IsType<ForbidResult>(result.Result);
  }

  [Fact]
  public async Task Create_WhenInviteeAlreadyInvited_ReturnsConflict()
  {
    await using var testApp = await CreateApp();
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InvitesController>(
      userEmail: "invites-dup@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var provider = services.GetRequiredService<ITenantInvitesProvider>();
    var first = await controller.Create(
      provider,
      tenant.Id,
      new CreateInviteRequestDto("dup@test.local"));
    Assert.IsType<CreatedAtActionResult>(first.Result);

    var second = await controller.Create(
      provider,
      tenant.Id,
      new CreateInviteRequestDto("dup@test.local"));

    var problem = Assert.IsType<ObjectResult>(second.Result);
    Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
  }

  [Fact]
  public async Task Delete_RemovesInvite()
  {
    await using var testApp = await CreateApp();
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InvitesController>(
      userEmail: "invites-delete@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var provider = services.GetRequiredService<ITenantInvitesProvider>();
    var createResult = await controller.Create(
      provider,
      tenant.Id,
      new CreateInviteRequestDto("doomed@test.local"));
    var created = Assert.IsType<CreatedAtActionResult>(createResult.Result);
    var dto = Assert.IsType<InviteResponseDto>(created.Value);

    var deleteResult = await controller.Delete(provider, dto.Id, tenant.Id);
    Assert.IsType<NoContentResult>(deleteResult);

    var getResult = await controller.GetAll(
      provider,
      services.GetRequiredService<IPermissionEvaluator>(),
      services.GetRequiredService<IResourceDescriptorFactory>(),
      tenant.Id);
    var ok = Assert.IsType<OkObjectResult>(getResult.Result);
    var response = Assert.IsType<InvitesResponseDto>(ok.Value);
    Assert.DoesNotContain(response.Items, x => x.Id == dto.Id);
  }

  [Fact]
  public async Task Delete_WhenInviteUnknown_ReturnsNotFoundProblem()
  {
    await using var testApp = await CreateApp();
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InvitesController>(
      userEmail: "invites-unknowndelete@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var result = await controller.Delete(
      services.GetRequiredService<ITenantInvitesProvider>(),
      Guid.NewGuid(),
      tenant.Id);

    var problem = Assert.IsType<ObjectResult>(result);
    Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);
  }

  [Fact]
  public async Task GetAll_ReturnsOnlyCallersTenantInvites()
  {
    await using var testApp = await CreateApp();
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InvitesController>(
      userEmail: "invites-isolation@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var provider = services.GetRequiredService<ITenantInvitesProvider>();
    await controller.Create(
      provider,
      tenant.Id,
      new CreateInviteRequestDto("mine@test.local"));

    // Seed an invite in a foreign tenant directly. The V1 list must never surface it.
    var foreignTenant = await services.CreateTestTenant("Invites Isolation Foreign");
    var foreignInvite = await provider.CreateInvite(
      "theirs@test.local",
      foreignTenant.Id,
      TestContext.Current.CancellationToken);
    Assert.True(foreignInvite.IsSuccess);

    var getResult = await controller.GetAll(
      provider,
      services.GetRequiredService<IPermissionEvaluator>(),
      services.GetRequiredService<IResourceDescriptorFactory>(),
      tenant.Id);

    var ok = Assert.IsType<OkObjectResult>(getResult.Result);
    var response = Assert.IsType<InvitesResponseDto>(ok.Value);

    Assert.Contains(response.Items, x => x.InviteeEmail == "mine@test.local");
    Assert.DoesNotContain(response.Items, x => x.InviteeEmail == "theirs@test.local");
  }

  [Fact]
  public async Task GetAll_WhenCallerLacksTenantUsersWrite_OmitsActivationCode()
  {
    await using var testApp = await CreateApp();
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;
    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InvitesController>(
      userEmail: "invites-codemgr@test.local",
      presets: PermissionPresets.TenantAdministrator);

    var provider = services.GetRequiredService<ITenantInvitesProvider>();
    await controller.Create(
      provider,
      tenant.Id,
      new CreateInviteRequestDto("coded@test.local"));

    // A device-scoped user has no users.read or tenant.users.write grants. The endpoint is
    // invoked directly here, so only the in-handler code gate applies.
    var readOnlyUser = await services.CreateTestUser(
      tenant.Id,
      "invites-readonly@t.local",
      PermissionPresets.DeviceSuperUser);
    var readOnlyController = await scope.CreateControllerWithUser<InvitesController>(readOnlyUser);

    var getResult = await readOnlyController.GetAll(
      provider,
      services.GetRequiredService<IPermissionEvaluator>(),
      services.GetRequiredService<IResourceDescriptorFactory>(),
      tenant.Id);

    var ok = Assert.IsType<OkObjectResult>(getResult.Result);
    var response = Assert.IsType<InvitesResponseDto>(ok.Value);
    var invite = response.Items.Single(x => x.InviteeEmail == "coded@test.local");

    Assert.Equal(InviteConfirmationBasePath, invite.InviteUrl.AbsolutePath);
  }

  private Task<TestApp> CreateApp()
  {
    return TestAppBuilder.CreateTestApp(
      _testOutput,
      extraConfiguration: new Dictionary<string, string?>
      {
        ["AppOptions:PublicBaseUrl"] = PublicBaseUrl,
      });
  }
}
