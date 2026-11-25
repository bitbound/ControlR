using Bunit;
using ControlR.Web.Client.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;

namespace ControlR.Web.Client.Tests;

/// <summary>
/// The script library asks for a name before it creates anything, so a prompt has to consult the
/// caller's check for that name. A refused name keeps the dialog open and says why. An accepted
/// one comes back as the value the caller will create with.
/// </summary>
public class PromptDialogValidationTests
{
  private const string TakenName = "Ops";

  // Stands in for the scripts page check, where a folder name that is already taken cannot be used.
  private static Func<string?, string?> RefuseTakenName => value =>
    string.Equals(value?.Trim(), TakenName, StringComparison.Ordinal)
      ? $"A folder named '{TakenName}' already exists here."
      : null;

  [Fact]
  public async Task ShowPrompt_WhenValidatorAcceptsTheValue_ReturnsThatValue()
  {
    await using var ctx = CreateContext(out var provider, out var dialogService);

    var prompt = ShowFolderPrompt(dialogService);
    await SubmitValueAsync(provider, "Nightly");

    // Closing the dialog is renderer work, so wait on the dispatcher rather than the task alone.
    provider.WaitForAssertion(() => Assert.True(prompt.IsCompleted), TimeSpan.FromSeconds(3));
    Assert.Equal("Nightly", await prompt);
  }

  [Fact]
  public async Task ShowPrompt_WhenValidatorRefusesTheValue_KeepsTheDialogOpen()
  {
    await using var ctx = CreateContext(out var provider, out var dialogService);

    var prompt = ShowFolderPrompt(dialogService);
    await SubmitValueAsync(provider, TakenName);

    provider.WaitForAssertion(
      () => Assert.Contains($"A folder named '{TakenName}' already exists here.", provider.Markup),
      TimeSpan.FromSeconds(3));
    Assert.Equal("disabled", SubmitState(provider));
    Assert.False(prompt.IsCompleted);
  }

  private static BunitContext CreateContext(
    out IRenderedComponent<MudDialogProvider> provider,
    out IDialogService dialogService)
  {
    var ctx = new BunitContext();
    ctx.JSInterop.Mode = JSRuntimeMode.Loose;
    ctx.Services.AddMudServices();
    ctx.Services.AddSingleton(Mock.Of<ISnackbar>());

    // MudDialog only renders inside a dialog provider, so show the prompt the way the app does.
    provider = ctx.Render<MudDialogProvider>();
    dialogService = ctx.Services.GetRequiredService<IDialogService>();

    return ctx;
  }

  /// <summary>
  /// Opens the prompt the way the create flow does, seeded with a name the validator accepts.
  /// </summary>
  private static Task<string?> ShowFolderPrompt(IDialogService dialogService) =>
    dialogService.ShowPrompt(
      "New Folder",
      inputLabel: "Name",
      initialValue: "New folder",
      validator: RefuseTakenName);

  private static string SubmitState(IRenderedComponent<MudDialogProvider> provider) =>
    provider.FindAll("button")
      .First(button => button.TextContent.Contains("Submit"))
      .HasAttribute("disabled")
        ? "disabled"
        : "enabled";

  private static async Task SubmitValueAsync(
    IRenderedComponent<MudDialogProvider> provider,
    string value)
  {
    provider.WaitForAssertion(
      () => Assert.NotNull(provider.Find("input")),
      TimeSpan.FromSeconds(3));

    var input = provider.Find("input");
    await provider.InvokeAsync(() => input.Input(value));

    var submit = provider.FindAll("button").First(button => button.TextContent.Contains("Submit"));
    await provider.InvokeAsync(() => submit.Click());
  }
}
