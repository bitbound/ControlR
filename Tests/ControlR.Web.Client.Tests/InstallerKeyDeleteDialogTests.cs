using Bunit;
using ControlR.Web.Client.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;

namespace ControlR.Web.Client.Tests;

/// <summary>
/// Pins the delete dialog's contracts with the page: the confirm button carries the same danger
/// styling as the revoke dialog, and confirming hands the caller an uncanceled result.
/// </summary>
public class InstallerKeyDeleteDialogTests
{
  [Fact]
  public async Task Confirm_ReturnsAnUncanceledResult()
  {
    await using var ctx = CreateContext();
    var provider = ctx.Render<MudDialogProvider>();
    var dialogRef = await ShowDeleteDialog(ctx);

    await provider.InvokeAsync(() => FindDeleteButton(provider).Click());

    var result = await dialogRef.Result;
    Assert.NotNull(result);
    Assert.False(result.Canceled);
  }

  [Fact]
  public async Task ConfirmButton_IsErrorAndFilled()
  {
    await using var ctx = CreateContext();
    var provider = ctx.Render<MudDialogProvider>();
    await ShowDeleteDialog(ctx);

    Assert.Contains("mud-button-filled-error", FindDeleteButton(provider).ClassName);
  }

  private static BunitContext CreateContext()
  {
    var ctx = new BunitContext();
    ctx.JSInterop.Mode = JSRuntimeMode.Loose;
    ctx.Services.AddMudServices();
    ctx.Services.AddSingleton(Mock.Of<ISnackbar>());
    return ctx;
  }

  private static AngleSharp.Dom.IElement FindDeleteButton(IRenderedComponent<MudDialogProvider> provider) =>
    provider.FindAll("button").First(b => b.TextContent.Contains("Delete"));

  private static Task<IDialogReference> ShowDeleteDialog(BunitContext ctx)
  {
    var parameters = new DialogParameters
    {
      { nameof(InstallerKeyDeleteDialog.KeyLabel), "Test key" }
    };

    return ctx.Services.GetRequiredService<IDialogService>()
      .ShowAsync<InstallerKeyDeleteDialog>("Confirm Delete", parameters);
  }
}
