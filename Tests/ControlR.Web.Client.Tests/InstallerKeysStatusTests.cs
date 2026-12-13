using System.Net;
using System.Security.Claims;
using Bunit;
using ControlR.ApiClient;
using ControlR.ApiClient.Interfaces.V1;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.InstallerKeys;
using ControlR.Libraries.Api.Contracts.Enums;
using ControlR.Web.Client.Authz;
using ControlR.Web.Client.Components.Pages;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using MudBlazor.Services;

namespace ControlR.Web.Client.Tests;

/// <summary>
/// Pins what the status chip says for the status the server reported, so the wording cannot drift
/// from the server-owned status without a test failing.
/// </summary>
public class InstallerKeysStatusTests
{
  [Fact]
  public async Task StatusChip_ShowsAutoUninstallsWithTheRevokedReason()
  {
    await using var ctx = CreateContext(
      new InstallerKeyDto(
        Guid.NewGuid(),
        Guid.NewGuid(),
        "Owner",
        InstallerKeyType.Persistent,
        DateTimeOffset.UtcNow,
        RevokedAt: DateTimeOffset.UtcNow,
        RevokedReason: InstallerKeyRevokedReason.Compromised,
        Status: InstallerKeyStatus.AutoUninstalls));

    var cut = ctx.Render<InstallerKeys>();

    cut.WaitForAssertion(
      () => Assert.Contains("Auto-Uninstalls - Compromised", ChipTexts(cut)),
      TimeSpan.FromSeconds(3));
  }

  [Fact]
  public async Task StatusChip_ShowsTheStatusTheServerReported()
  {
    // The expiration is still in the future on any clock a browser would read, so a chip that says
    // Expired can only have come from the status the server sent.
    await using var ctx = CreateContext(
      new InstallerKeyDto(
        Guid.NewGuid(),
        Guid.NewGuid(),
        "Owner",
        InstallerKeyType.Limited,
        DateTimeOffset.UtcNow,
        Expiration: DateTimeOffset.UtcNow.AddDays(30),
        Status: InstallerKeyStatus.Expired));

    var cut = ctx.Render<InstallerKeys>();

    cut.WaitForAssertion(
      () => Assert.Contains("Expired", ChipTexts(cut)),
      TimeSpan.FromSeconds(3));
  }

  private static IReadOnlyList<string> ChipTexts(IRenderedComponent<InstallerKeys> cut) =>
    [.. cut.FindAll(".mud-chip").Select(x => x.TextContent.Trim())];

  private static IControlrApi CreateApi(IReadOnlyList<InstallerKeyDto> keys)
  {
    var installerKeys = new Mock<IInstallerKeysApi>();
    installerKeys
      .Setup(x => x.GetAllInstallerKeys(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync(new ApiResult<InstallerKeysResponseDto>(
        new InstallerKeysResponseDto { Items = [.. keys] },
        isSuccess: true,
        HttpStatusCode.OK));

    var v1 = new Mock<IControlrV1Api>();
    v1.SetupGet(x => x.InstallerKeys).Returns(installerKeys.Object);

    var api = new Mock<IControlrApi>();
    api.SetupGet(x => x.V1).Returns(v1.Object);

    return api.Object;
  }

  private static BunitContext CreateContext(params InstallerKeyDto[] keys)
  {
    var ctx = new BunitContext();
    ctx.JSInterop.Mode = JSRuntimeMode.Loose;
    ctx.Services.AddMudServices();
    ctx.Services.AddSingleton(Mock.Of<ISnackbar>());
    ctx.Services.AddSingleton(NullLogger<InstallerKeys>.Instance);
    ctx.Services.AddSingleton<AuthenticationStateProvider>(new TenantAuthenticationStateProvider());
    ctx.Services.AddSingleton(CreateApi(keys));

    return ctx;
  }

  private sealed class TenantAuthenticationStateProvider : AuthenticationStateProvider
  {
    public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
      Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(
      [
        new Claim(UserClaimTypes.TenantId, Guid.NewGuid().ToString()),
        new Claim(UserClaimTypes.UserId, Guid.NewGuid().ToString()),
      ], "TestAuth"))));
  }
}
