using ControlR.Web.Server.Api.Internal;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Mvc;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// Request validation on the deprecated internal installer-keys create endpoint. It shares the limit
/// rules with its V1 replacement but not the code path that applies them.
/// </summary>
public class InstallerKeysInternalControllerTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task Create_WhenDeclaredTimeBasedKeyOmitsExpiration_ReturnsBadRequest()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();

    var (controller, _, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Internal Tenant",
      "internallimits@test.local");

    var result = await controller.Create(
      new InternalDtos.CreateInstallerKeyRequestDto(InstallerKeyType.TimeBased));

    var problem = Assert.IsType<ProblemDetails>(Assert.IsType<ObjectResult>(result.Result!).Value);
    Assert.Equal(400, problem.Status);
  }
}
