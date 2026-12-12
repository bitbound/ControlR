using Bunit;
using ControlR.Libraries.Api.Contracts.Enums;
using ControlR.Web.Client.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;

namespace ControlR.Web.Client.Tests;

/// <summary>
/// Pins the revoke dialog's contracts with the page: the uninstall warning appears whenever the
/// key's policy or the chosen reason orders it, the no-uninstall case says the installed agents
/// keep running, and confirming hands the caller the reason to send.
/// </summary>
public class InstallerKeyRevokeDialogTests
{
  [Fact]
  public async Task Body_ShowsKeepRunning_WhenNothingOrdersAnUninstall()
  {
    await using var ctx = CreateContext();
    var provider = ctx.Render<MudDialogProvider>();
    await ShowRevokeDialog(ctx, uninstallsAgents: false);

    provider.WaitForAssertion(
      () => Assert.Contains(provider.FindAll("p"), p => p.TextContent.Contains("keep running")),
      TimeSpan.FromSeconds(3));
    Assert.DoesNotContain(provider.FindAll(".mud-alert"), a => a.TextContent.Contains("uninstalled"));
  }

  [Fact]
  public async Task Submit_ReturnsTheSelectedReason()
  {
    await using var ctx = CreateContext();
    var provider = ctx.Render<MudDialogProvider>();
    var dialogRef = await ShowRevokeDialog(ctx, uninstallsAgents: false);

    var revoke = provider.FindAll("button").First(b => b.TextContent.Contains("Revoke"));
    await provider.InvokeAsync(() => revoke.Click());

    var result = await dialogRef.Result;
    Assert.NotNull(result);
    Assert.False(result.Canceled);
    Assert.Equal<object>(InstallerKeyRevokedReason.Retired, result.Data);
  }

  [Fact]
  public async Task Warning_Appears_WhenTheKeyPolicyUninstallsAgents()
  {
    await using var ctx = CreateContext();
    var provider = ctx.Render<MudDialogProvider>();
    await ShowRevokeDialog(ctx, uninstallsAgents: true);

    // Nothing has been picked yet, so this warning can only have come from the key's own policy.
    provider.WaitForAssertion(
      () => Assert.Contains(provider.FindAll(".mud-alert"), a => a.TextContent.Contains("uninstalled")),
      TimeSpan.FromSeconds(3));
  }

  private static BunitContext CreateContext()
  {
    var ctx = new BunitContext();
    ctx.JSInterop.Mode = JSRuntimeMode.Loose;
    ctx.Services.AddMudServices();
    ctx.Services.AddSingleton(Mock.Of<ISnackbar>());
    return ctx;
  }

  private static Task<IDialogReference> ShowRevokeDialog(BunitContext ctx, bool uninstallsAgents)
  {
    var parameters = new DialogParameters
    {
      { nameof(InstallerKeyRevokeDialog.KeyLabel), "Test key" },
      { nameof(InstallerKeyRevokeDialog.UninstallsAgents), uninstallsAgents }
    };

    return ctx.Services.GetRequiredService<IDialogService>()
      .ShowAsync<InstallerKeyRevokeDialog>("Revoke Installer Key", parameters);
  }
}
