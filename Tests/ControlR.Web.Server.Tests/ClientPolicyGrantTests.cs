using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.Authorization;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

public class ClientPolicyGrantTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task GetGrantedPolicies_DeviceScopedAllowDoesNotCreateGlobalGrant()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.App.Services.CreateTestTenant();
    await SeedFirstUser(testApp, tenant.Id);
    var user = await testApp.App.Services.CreateTestUser(tenant.Id);
    var device = await testApp.App.Services.CreateTestDevice(tenant.Id);

    await SeedAssignment(testApp, new PermissionAssignment
    {
      PrincipalKind = PermissionPrincipalKind.User,
      PrincipalId = user.Id,
      PermissionName = PermissionNames.DeviceTagsWrite,
      Effect = PermissionEffect.Allow,
      ScopeKind = PermissionScopeKind.Device,
      ScopeId = device.Id,
      OwningTenantId = tenant.Id,
      IsEnabled = true
    });

    var evaluator = GetEvaluator(testApp);
    var principal = CreateUserPrincipal(user.Id, tenant.Id);

    var result = await evaluator.GetGrantedPolicies(principal, TestContext.Current.CancellationToken);

    // DeviceTagsWrite maps to RequireTagsWrite only at tenant scope; a device-scoped allow must
    // not surface as a global client grant for tag management.
    Assert.DoesNotContain(PolicyNames.RequireTagsWrite, result);
  }

  [Fact]
  public async Task GetGrantedPolicies_DisabledExperimentalFlagsHideFeaturePolicies()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(
      _testOutput,
      new Dictionary<string, string?>
      {
        ["ExperimentalFeatures:EnableScripting"] = "false",
        ["ExperimentalFeatures:EnableFlashAssist"] = "false",
      });
    var tenant = await testApp.App.Services.CreateTestTenant();
    await SeedFirstUser(testApp, tenant.Id);
    var user = await testApp.App.Services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    await SeedAssignment(testApp, new PermissionAssignment
    {
      PrincipalKind = PermissionPrincipalKind.User,
      PrincipalId = user.Id,
      PermissionName = PermissionNames.AssistSessionsConnect,
      Effect = PermissionEffect.Allow,
      ScopeKind = PermissionScopeKind.Tenant,
      ScopeId = tenant.Id,
      OwningTenantId = tenant.Id,
      IsEnabled = true
    });

    var evaluator = GetEvaluator(testApp);
    var principal = CreateUserPrincipal(user.Id, tenant.Id);

    var result = await evaluator.GetGrantedPolicies(principal, TestContext.Current.CancellationToken);

    // The preset grants the scripting permissions and the assist grant is seeded above, but both
    // features are disabled, so none of their policies project to the client.
    Assert.DoesNotContain(PolicyNames.RequireScriptsAnyRead, result);
    Assert.DoesNotContain(PolicyNames.RequireScriptSchedulesRead, result);
    Assert.DoesNotContain(PolicyNames.RequireAssistSessionsConnect, result);
    // A non-experimental policy from the same preset still projects.
    Assert.Contains(PolicyNames.RequireCustomersRead, result);
  }

  [Fact]
  public async Task GetGrantedPolicies_EnabledExperimentalFlagsProjectFeaturePolicies()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(
      _testOutput,
      new Dictionary<string, string?>
      {
        ["ExperimentalFeatures:EnableScripting"] = "true",
        ["ExperimentalFeatures:EnableFlashAssist"] = "true",
      });
    var tenant = await testApp.App.Services.CreateTestTenant();
    await SeedFirstUser(testApp, tenant.Id);
    var user = await testApp.App.Services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    await SeedAssignment(testApp, new PermissionAssignment
    {
      PrincipalKind = PermissionPrincipalKind.User,
      PrincipalId = user.Id,
      PermissionName = PermissionNames.AssistSessionsConnect,
      Effect = PermissionEffect.Allow,
      ScopeKind = PermissionScopeKind.Tenant,
      ScopeId = tenant.Id,
      OwningTenantId = tenant.Id,
      IsEnabled = true
    });

    var evaluator = GetEvaluator(testApp);
    var principal = CreateUserPrincipal(user.Id, tenant.Id);

    var result = await evaluator.GetGrantedPolicies(principal, TestContext.Current.CancellationToken);

    Assert.Contains(PolicyNames.RequireScriptsAnyRead, result);
    Assert.Contains(PolicyNames.RequireScriptSchedulesRead, result);
    Assert.Contains(PolicyNames.RequireAssistSessionsConnect, result);
  }

  [Theory]
  [InlineData(true, false)]
  [InlineData(false, true)]
  public async Task GetGrantedPolicies_MixedExperimentalFlagsHideOnlyTheDisabledFeature(
    bool enableScripting, bool enableFlashAssist)
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(
      _testOutput,
      new Dictionary<string, string?>
      {
        ["ExperimentalFeatures:EnableScripting"] = enableScripting ? "true" : "false",
        ["ExperimentalFeatures:EnableFlashAssist"] = enableFlashAssist ? "true" : "false",
      });
    var tenant = await testApp.App.Services.CreateTestTenant();
    await SeedFirstUser(testApp, tenant.Id);
    var user = await testApp.App.Services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    await SeedAssignment(testApp, new PermissionAssignment
    {
      PrincipalKind = PermissionPrincipalKind.User,
      PrincipalId = user.Id,
      PermissionName = PermissionNames.AssistSessionsConnect,
      Effect = PermissionEffect.Allow,
      ScopeKind = PermissionScopeKind.Tenant,
      ScopeId = tenant.Id,
      OwningTenantId = tenant.Id,
      IsEnabled = true
    });

    var evaluator = GetEvaluator(testApp);
    var principal = CreateUserPrincipal(user.Id, tenant.Id);

    var result = await evaluator.GetGrantedPolicies(principal, TestContext.Current.CancellationToken);

    // Each feature's policies project only when its own flag is on, independent of the other flag.
    Assert.Equal(enableScripting, result.Contains(PolicyNames.RequireScriptsAnyRead));
    Assert.Equal(enableFlashAssist, result.Contains(PolicyNames.RequireAssistSessionsConnect));
  }

  [Fact]
  public async Task GetGrantedPolicies_NormalUserGetsNoUnrelatedPolicies()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.App.Services.CreateTestTenant();
    await SeedFirstUser(testApp, tenant.Id);
    var user = await testApp.App.Services.CreateTestUser(tenant.Id);

    var evaluator = GetEvaluator(testApp);
    var principal = CreateUserPrincipal(user.Id, tenant.Id);

    var result = await evaluator.GetGrantedPolicies(principal, TestContext.Current.CancellationToken);

    Assert.DoesNotContain(PolicyNames.RequireServerSettingsWrite, result);
  }

  [Fact]
  public async Task GetGrantedPolicies_ServerAdminGrantsServerPolicies()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.App.Services.CreateTestTenant();
    await SeedFirstUser(testApp, tenant.Id);
    var user = await testApp.App.Services.CreateTestUser(tenant.Id, presets: PermissionPresets.ServerAdministrator);

    var evaluator = GetEvaluator(testApp);
    var principal = CreateUserPrincipal(user.Id, tenant.Id);

    var result = await evaluator.GetGrantedPolicies(principal, TestContext.Current.CancellationToken);

    Assert.Contains(PolicyNames.RequireServerSettingsWrite, result);
    Assert.Contains(PolicyNames.RequireServerTelemetryRead, result);
  }

  [Fact]
  public async Task GetGrantedPolicies_TenantAdminGrantsTenantPolicies()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.App.Services.CreateTestTenant();
    await SeedFirstUser(testApp, tenant.Id);
    var user = await testApp.App.Services.CreateTestUser(tenant.Id, presets: PermissionPresets.TenantAdministrator);

    var evaluator = GetEvaluator(testApp);
    var principal = CreateUserPrincipal(user.Id, tenant.Id);

    var result = await evaluator.GetGrantedPolicies(principal, TestContext.Current.CancellationToken);

    Assert.Contains(PolicyNames.RequireCustomersRead, result);
    Assert.Contains(PolicyNames.RequireCustomersWrite, result);
  }

  [Fact]
  public async Task GetGrantedPolicies_TenantDenyRemovesMappedPolicy()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.App.Services.CreateTestTenant();
    await SeedFirstUser(testApp, tenant.Id);
    var user = await testApp.App.Services.CreateTestUser(tenant.Id);

    await SeedAssignment(testApp, new PermissionAssignment
    {
      PrincipalKind = PermissionPrincipalKind.User,
      PrincipalId = user.Id,
      PermissionName = PermissionNames.TenantCustomersRead,
      Effect = PermissionEffect.Allow,
      ScopeKind = PermissionScopeKind.Tenant,
      ScopeId = tenant.Id,
      OwningTenantId = tenant.Id,
      IsEnabled = true
    });

    await SeedAssignment(testApp, new PermissionAssignment
    {
      PrincipalKind = PermissionPrincipalKind.User,
      PrincipalId = user.Id,
      PermissionName = PermissionNames.TenantCustomersRead,
      Effect = PermissionEffect.Deny,
      ScopeKind = PermissionScopeKind.Tenant,
      ScopeId = tenant.Id,
      OwningTenantId = tenant.Id,
      IsEnabled = true
    });

    var evaluator = GetEvaluator(testApp);
    var principal = CreateUserPrincipal(user.Id, tenant.Id);

    var result = await evaluator.GetGrantedPolicies(principal, TestContext.Current.CancellationToken);

    Assert.DoesNotContain(PolicyNames.RequireCustomersRead, result);
  }

  private static PrincipalDescriptor CreateUserPrincipal(Guid userId, Guid tenantId) =>
    new(PrincipalType.User, userId, tenantId, AuthMethod: "cookie");

  private static IPermissionEvaluator GetEvaluator(TestApp testApp) =>
    testApp.App.Services.GetRequiredService<IPermissionEvaluator>();

  private static async Task SeedAssignment(TestApp testApp, PermissionAssignment assignment)
  {
    using var scope = testApp.App.Services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    db.PermissionAssignments.Add(assignment);
    await db.SaveChangesAsync();
  }

  private static async Task SeedFirstUser(TestApp testApp, Guid tenantId)
  {
    await testApp.App.Services.CreateTestUser(
      tenantId,
      email: $"seed-{Guid.NewGuid():N}@t.local");
  }
}
