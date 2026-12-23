using Bunit;
using ControlR.Libraries.Api.Contracts.Authz;
using ControlR.Web.Client.Components.Layout;
using ControlR.Web.Client.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Security.Claims;
using InternalDtos = ControlR.Libraries.Api.Contracts.Dtos.ServerApi.Internal;

namespace ControlR.Web.Client.Tests;

/// <summary>
/// Pins what MainLayout renders for gated sessions. The DisableMainUi gate replaces the whole page,
/// chrome included, with the not-found view, and a credential (non-full) session gets the
/// device-access notice instead of the shell. A gated page body is never instantiated.
/// </summary>
public class MainLayoutGateTests
{
  [Fact]
  public async Task RendersNotFoundViewWithoutChrome_WhenMainUiDisabled()
  {
    await using var ctx = new BunitContext();
    LayoutTestHost.AddMainLayoutServices(ctx);

    ctx.JSInterop.Mode = JSRuntimeMode.Loose;
    ctx.AddBunitPersistentComponentState();
    ctx.SetRendererInfo(new RendererInfo("ssr", isInteractive: false));

    // The body stands in for whatever page the router asked for, so the assertions below can tell
    // whether it was rendered at all.
    var cut = ctx.Render<MainLayout>(parameters => parameters
      .AddCascadingValue("MainUiDisabled", true)
      .Add(p => p.Body, builder => builder.AddMarkupContent(0, "<div id='gated-body-marker'></div>")));

    Assert.NotEmpty(cut.FindAll(".not-found-container"));
    Assert.Empty(cut.FindAll("#gated-body-marker"));

    // The app chrome goes with the body.
    Assert.Empty(cut.FindAll(".mud-appbar"));
    Assert.Empty(cut.FindAll(".mud-navmenu"));

    // The gate passes HideActionButtons, so the view's recovery links stay out too.
    Assert.Empty(cut.FindAll(".action-button"));
  }

  [Fact]
  public async Task RendersDeviceAccessNoticeWithoutChrome_WhenSessionIsNotFull()
  {
    await using var ctx = new BunitContext();
    LayoutTestHost.AddMainLayoutServices(ctx);
    ctx.Services.AddSingleton<AuthenticationStateProvider>(new FixedSessionState(fullSession: false));
    ctx.Services.AddSingleton(BuildPreferencesProvider());

    ctx.JSInterop.Mode = JSRuntimeMode.Loose;
    ctx.AddBunitPersistentComponentState();
    ctx.SetRendererInfo(new RendererInfo("ssr", isInteractive: false));

    var cut = ctx.Render<MainLayout>(parameters => parameters
      .AddCascadingValue("MainUiDisabled", false)
      .Add(p => p.Body, builder => builder.AddMarkupContent(0, "<div id='gated-body-marker'></div>")));

    Assert.Contains("This session can only access the device page.", cut.Markup, StringComparison.Ordinal);
    Assert.Empty(cut.FindAll("#gated-body-marker"));
    Assert.Empty(cut.FindAll(".mud-appbar"));
    Assert.Empty(cut.FindAll(".mud-navmenu"));
  }

  private static IUserPreferencesProvider BuildPreferencesProvider()
  {
    var mock = new Mock<IUserPreferencesProvider>();
    mock
      .Setup(p => p.GetPreferences())
      .ReturnsAsync(new InternalDtos.UserPreferencesDto(0, 0, 0, 0, false, false, default, false, false, false, false, false, false, default, 0, 0, false, false, default, string.Empty, default));
    return mock.Object;
  }

  private sealed class FixedSessionState(bool fullSession) : AuthenticationStateProvider
  {
    public override Task<AuthenticationState> GetAuthenticationStateAsync()
    {
      List<Claim> claims = [new(ClaimTypes.Name, "device-tech")];

      if (fullSession)
      {
        claims.Add(new Claim(SessionPolicies.FullSessionClaimType, "true"));
      }

      return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies"))));
    }
  }
}
