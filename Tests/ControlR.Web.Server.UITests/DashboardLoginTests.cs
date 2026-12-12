using Microsoft.Playwright;

namespace ControlR.Web.Server.UITests;

public class DashboardLoginTests
{
  [Fact]
  public async Task Login_WithBootstrapAdmin_NavigatesToDashboard()
  {
    await using var session = await UiBrowserSession.Create();
    var page = session.Page;

    await page.GotoAsync($"{session.Options.BaseUrl}Account/Login");

    // Fill credentials using MudBlazor placeholder-based selectors
    await page.GetByPlaceholder("name@example.com").FillAsync(UiTestConstants.BootstrapAdminEmail);
    await page.GetByPlaceholder("password").FillAsync(UiTestConstants.BootstrapAdminPassword);

    // Submit — use substring match to handle possible whitespace normalization
    await page.GetByRole(AriaRole.Button, new() { Name = "Log" }).ClickAsync();

    await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

    Assert.DoesNotContain("/Account/Login", page.Url);

    await session.SaveScreenshot(nameof(DashboardLoginTests) + "_" + nameof(Login_WithBootstrapAdmin_NavigatesToDashboard));
  }
}
