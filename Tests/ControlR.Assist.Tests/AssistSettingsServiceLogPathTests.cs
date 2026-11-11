using ControlR.Assist.Services;
using ControlR.Libraries.Shared.Constants;

namespace ControlR.Assist.Tests;

public sealed class AssistSettingsServiceLogPathTests
{
  [Fact]
  public void GetLogFilePath_PlacesTheLogUnderTheInstanceDirectory()
  {
    var path = AssistSettingsService.GetLogFilePath("dev1", "ControlR.Assist");

    Assert.StartsWith(AssistSettingsService.AppDataDirectoryPath, path);
    Assert.EndsWith(Path.Combine("dev1", "assist.log"), path);
  }

  [Fact]
  public void GetLogFilePath_PrefersTheInstanceIdOverTheInstallDirectory()
  {
    var path = AssistSettingsService.GetLogFilePath("exp", "ControlR.Assist");

    Assert.EndsWith(Path.Combine("exp", "assist.log"), path);
  }

  // The app has no launcher to pass --instance-id, so this is the path a real install takes. Two
  // same-brand installs sitting in different directories must not end up on one log file.
  [Fact]
  public void GetLogFilePath_WithNoInstanceId_SeparatesTwoInstallsByDirectory()
  {
    var devInstall = AssistSettingsService.GetLogFilePath(null, "ControlR.Assist.dev");
    var prodInstall = AssistSettingsService.GetLogFilePath(null, "ControlR.Assist");

    Assert.EndsWith(Path.Combine("ControlR.Assist.dev", "assist.log"), devInstall);
    Assert.NotEqual(devInstall, prodInstall);
  }

  [Theory]
  [InlineData(null, null)]
  [InlineData("", "   ")]
  [InlineData("   ", "")]
  public void GetLogFilePath_WithNothingToIdentifyTheInstance_UsesTheDefault(
    string? instanceId,
    string? installDirectoryName)
  {
    var path = AssistSettingsService.GetLogFilePath(instanceId, installDirectoryName);

    Assert.EndsWith(Path.Combine(AppConstants.DefaultInstanceId, "assist.log"), path);
  }
}
