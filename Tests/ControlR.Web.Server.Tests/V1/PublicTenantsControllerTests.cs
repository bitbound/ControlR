using System.Net;
using System.Reflection;
using System.Text.Json;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.PublicTenants;
using ControlR.Web.Server.Api.V1;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests.V1;

public class PublicTenantsControllerTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task Get_WhenAnonymous_ReturnsOnlyTenantIdsAndNames()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var alpha = await testServer.Services.CreateTestTenant("Alpha Corp");
    var beta = await testServer.Services.CreateTestTenant("Beta Ltd");

    using var httpClient = await testServer.GetHttpClient();
    var response = await httpClient.GetAsync(
      HttpConstants.V1.PublicTenantsEndpoint,
      TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    using var document = JsonDocument.Parse(json);

    Assert.Equal(
      ["items"],
      document.RootElement.EnumerateObject().Select(x => x.Name).ToArray());

    var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();
    var returnedIds = items.Select(x => x.GetProperty("tenantId").GetGuid()).ToArray();
    Assert.Contains(alpha.Id, returnedIds);
    Assert.Contains(beta.Id, returnedIds);

    foreach (var item in items)
    {
      Assert.Equal(
        ["name", "tenantId"],
        item.EnumerateObject().Select(x => x.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    var namedById = items
      .ToDictionary(
        x => x.GetProperty("tenantId").GetGuid(),
        x => x.TryGetProperty("name", out var name) && name.ValueKind != JsonValueKind.Null ? name.GetString() : null);
    Assert.Equal("Alpha Corp", namedById[alpha.Id]);
    Assert.Equal("Beta Ltd", namedById[beta.Id]);

    Assert.Equal(
      [nameof(PublicTenantDto.Name), nameof(PublicTenantDto.TenantId)],
      typeof(PublicTenantDto)
        .GetProperties(BindingFlags.Instance | BindingFlags.Public)
        .Select(x => x.Name)
        .OrderBy(x => x, StringComparer.Ordinal)
        .ToArray());
  }

  [Fact]
  public async Task Get_WhenTenantNameNull_NameIsNull()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    await using var appDb = scope.ServiceProvider.GetRequiredService<AppDb>();

    var unnamed = new Tenant { Id = Guid.NewGuid(), Name = null };
    var named = new Tenant { Id = Guid.NewGuid(), Name = "Named Tenant" };
    appDb.Tenants.AddRange([unnamed, named]);
    await appDb.SaveChangesAsync(TestContext.Current.CancellationToken);

    var controller = scope.CreateController<PublicTenantsController>();
    var result = await controller.Get(appDb, TestContext.Current.CancellationToken);

    var payload = Assert.IsType<PublicTenantsResponseDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
    Assert.Null(Assert.Single(payload.Items, x => x.TenantId == unnamed.Id).Name);
    Assert.Equal("Named Tenant", Assert.Single(payload.Items, x => x.TenantId == named.Id).Name);

    var itemJson = JsonSerializer.Serialize(
      payload.Items.First(x => x.TenantId == unnamed.Id),
      new JsonSerializerOptions(JsonSerializerDefaults.Web));
    using var item = JsonDocument.Parse(itemJson);
    Assert.Equal(
      ["name", "tenantId"],
      item.RootElement.EnumerateObject().Select(x => x.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray());
    Assert.Equal(JsonValueKind.Null, item.RootElement.GetProperty("name").ValueKind);
  }
}
