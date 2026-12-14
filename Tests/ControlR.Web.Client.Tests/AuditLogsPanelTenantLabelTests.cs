using Bunit;
using ControlR.ApiClient;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.AuditLogs;
using ControlR.Web.Client.Authz;
using ControlR.Web.Client.Components.Shared;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using System.Security.Claims;

namespace ControlR.Web.Client.Tests;

/// <summary>
/// Pins the labels the tenant filter shows. A tenant created with the bootstrap admin or with a
/// user account carries no name, and the API reports that as an empty string, so a filter that
/// renders the raw name shows an empty dropdown.
/// </summary>
public class AuditLogsPanelTenantLabelTests
{
  [Fact]
  public async Task TenantFilter_LabelsUnnamedTenantWithItsId()
  {
    await using var ctx = new BunitContext();
    ctx.JSInterop.Mode = JSRuntimeMode.Loose;
    ctx.Services.AddMudServices();
    ctx.Services.AddSingleton(Mock.Of<ISnackbar>());
    ctx.Services.AddSingleton<ILogger<AuditLogsPanel>>(NullLogger<AuditLogsPanel>.Instance);

    var callerTenantId = Guid.NewGuid();
    var namedTenantId = Guid.NewGuid();
    var unnamedTenantId = Guid.NewGuid();

    var principal = new ClaimsPrincipal(new ClaimsIdentity(
      [new Claim(UserClaimTypes.TenantId, callerTenantId.ToString())], "Test"));
    ctx.Services.AddSingleton<AuthenticationStateProvider>(
      new StubAuthenticationStateProvider(principal));

    var api = new Mock<IControlrApi> { DefaultValue = DefaultValue.Mock };
    api.Setup(x => x.V1.Tenants.GetAllTenants(It.IsAny<CancellationToken>()))
      .ReturnsAsync(ApiResult.Ok(new TenantsResponseDto
      {
        Items =
        [
          new TenantSummaryDto(namedTenantId, "Named Tenant"),
          new TenantSummaryDto(unnamedTenantId, string.Empty)
        ]
      }));
    api.Setup(x => x.V1.AuditLogs.GetAuditLogs(
        It.IsAny<Guid>(),
        It.IsAny<int>(),
        It.IsAny<int>(),
        It.IsAny<string?>(),
        It.IsAny<string?>(),
        It.IsAny<string?>(),
        It.IsAny<Guid?>(),
        It.IsAny<string?>(),
        It.IsAny<DateTimeOffset?>(),
        It.IsAny<DateTimeOffset?>(),
        It.IsAny<CancellationToken>()))
      .ReturnsAsync(ApiResult.Ok(new AuditLogsResponseDto { Items = [], TotalItems = 0 }));
    ctx.Services.AddSingleton(api.Object);

    // The popover renders the filter's options, so the provider has to be in the tree for them
    // to reach the DOM.
    var provider = ctx.Render<MudPopoverProvider>();
    var cut = ctx.Render<AuditLogsPanel>(parameters => parameters.Add(x => x.ShowTenantFilter, true));

    await cut.InvokeAsync(() => cut.FindComponent<MudSelect<Guid?>>().Instance.OpenMenu());

    provider.WaitForAssertion(() =>
    {
      Assert.Contains("Named Tenant", provider.Markup);
      Assert.Contains(unnamedTenantId.ToString(), provider.Markup);
    });
  }

  private sealed class StubAuthenticationStateProvider(ClaimsPrincipal principal)
    : AuthenticationStateProvider
  {
    public override Task<AuthenticationState> GetAuthenticationStateAsync()
    {
      return Task.FromResult(new AuthenticationState(principal));
    }
  }
}
